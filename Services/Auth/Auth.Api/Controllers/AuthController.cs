using Auth.Api.Contracts;
using Auth.Api.Data;
using Auth.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Auth.Api.Controllers;

/// <summary>
/// Реєстрація, вхід і керування сесією. Через Gateway: http://localhost:5000/api/auth/...
/// Access-токен (15 хв) — у тілі відповіді; refresh-токен (7 днів) — лише в HttpOnly cookie,
/// тож JavaScript сторінки (і XSS-скрипт) його не прочитає.
/// </summary>
[ApiController]
[Route("api/auth")]
[Produces("application/json")]
public class AuthController(
    UserManager<ApplicationUser> users,
    SignInManager<ApplicationUser> signIn,
    TokenService tokens,
    IAccountEmailSender email,
    IOptions<JwtOptions> jwtOptions,
    IConfiguration configuration,
    IHostEnvironment environment,
    ILogger<AuthController> logger) : ControllerBase
{
    public const string RefreshCookie = "smakoviz_refresh";

    /// <summary>Реєстрація з роллю User. Вхід можливий лише після підтвердження email.</summary>
    [HttpPost("register")]
    [AllowAnonymous]
    [ProducesResponseType<RegisterResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Register(RegisterRequest request, CancellationToken ct)
    {
        if (await users.FindByEmailAsync(request.Email) is not null || await users.FindByNameAsync(request.UserName) is not null)
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "User already exists",
                detail: "Email or user name is already taken");

        var user = new ApplicationUser { Email = request.Email, UserName = request.UserName, FullName = request.FullName };
        var result = await users.CreateAsync(user, request.Password);   // вимоги до пароля — AddIdentity у Program.cs
        if (!result.Succeeded)
            return IdentityErrors(result);

        await users.AddToRoleAsync(user, PlatformAuth.UserRole);
        var link = await SendVerificationAsync(user, ct);
        logger.LogInformation("User {UserId} ({UserName}) registered", user.Id, user.UserName);

        return StatusCode(StatusCodes.Status201Created, new RegisterResponse(user.Id,
            "Registered. Confirm your email to sign in.",
            environment.IsDevelopment() ? link : null));   // у Development — посилання одразу у відповіді для зручності
    }

    /// <summary>Вхід: access-токен у тілі, refresh-токен у HttpOnly cookie. 5 невдалих спроб → блокування на 15 хв.</summary>
    [HttpPost("login")]
    [AllowAnonymous]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status423Locked)]
    public async Task<IActionResult> Login(LoginRequest request, CancellationToken ct)
    {
        var user = request.Login.Contains('@')
            ? await users.FindByEmailAsync(request.Login)
            : await users.FindByNameAsync(request.Login);
        if (user is null)
            return InvalidCredentials();

        // lockoutOnFailure: true — лічильник невдалих спроб і блокування (Lockout у Program.cs)
        var result = await signIn.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: true);
        if (result.IsLockedOut)
        {
            logger.LogWarning("Login for locked out user {UserId}", user.Id);
            return Problem(statusCode: StatusCodes.Status423Locked, title: "Account locked",
                detail: "Too many failed attempts. Try again later.");
        }
        if (result.IsNotAllowed)   // SignIn.RequireConfirmedEmail = true
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: "Email not confirmed",
                detail: "Confirm your email (see /api/auth/resend-verification) before signing in.");
        if (!result.Succeeded)
            return InvalidCredentials();

        user.LastLoginAt = DateTime.UtcNow;
        await users.UpdateAsync(user);

        var pair = await tokens.IssueAsync(user, ClientIp, ct);
        SetRefreshCookie(pair);
        logger.LogInformation("User {UserId} signed in", user.Id);
        return Ok(await ToResponseAsync(user, pair));
    }

    /// <summary>Нова пара токенів за refresh-токеном (cookie або тіло). Старий refresh одразу відкликається (ротація).</summary>
    [HttpPost("refresh-token")]
    [AllowAnonymous]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> RefreshToken(RefreshTokenRequest? request, CancellationToken ct)
    {
        var refreshToken = Request.Cookies[RefreshCookie] ?? request?.RefreshToken;
        if (string.IsNullOrWhiteSpace(refreshToken))
            return Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Refresh token is missing");

        var result = await tokens.RefreshAsync(refreshToken, ClientIp, ct);
        if (result.Tokens is null || result.User is null)
        {
            DeleteRefreshCookie();
            return Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Invalid refresh token",
                detail: result.Failure switch
                {
                    RefreshFailure.Expired => "Refresh token expired. Sign in again.",
                    RefreshFailure.Reused => "Refresh token was already used. All sessions were revoked for safety.",
                    RefreshFailure.UserBlocked => "Account is locked.",
                    _ => "Refresh token not found."
                });
        }

        SetRefreshCookie(result.Tokens);
        return Ok(await ToResponseAsync(result.User, result.Tokens));
    }

    /// <summary>Відкликати refresh-токен (свій; адміністратор — будь-чий).</summary>
    [HttpPost("revoke-token")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RevokeToken(RefreshTokenRequest? request, CancellationToken ct)
    {
        var refreshToken = request?.RefreshToken ?? Request.Cookies[RefreshCookie];
        if (string.IsNullOrWhiteSpace(refreshToken))
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Refresh token is missing");

        var ownerId = User.IsInRole(PlatformAuth.AdminRole) ? null : User.GetUserId();   // owner-перевірка
        if (!await tokens.RevokeAsync(refreshToken, ownerId, ClientIp, "Revoked by user", ct))
            return Problem(statusCode: StatusCodes.Status404NotFound, title: "Active refresh token not found");

        if (Request.Cookies[RefreshCookie] == refreshToken)
            DeleteRefreshCookie();
        return NoContent();
    }

    /// <summary>Вихід: відкликає refresh-токен із cookie (?allDevices=true — усі сесії) і видаляє cookie.</summary>
    [HttpPost("logout")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout([FromQuery] bool allDevices, CancellationToken ct)
    {
        var userId = User.GetUserId()!;
        if (allDevices)
            await tokens.RevokeAllAsync(userId, ClientIp, "Logout from all devices", ct);
        else if (Request.Cookies[RefreshCookie] is { } refreshToken)
            await tokens.RevokeAsync(refreshToken, userId, ClientIp, "Logout", ct);

        DeleteRefreshCookie();
        logger.LogInformation("User {UserId} signed out (all devices: {AllDevices})", userId, allDevices);
        return NoContent();
    }

    /// <summary>Поточний користувач (з токена).</summary>
    [HttpGet("me")]
    [Authorize]
    [ProducesResponseType<UserDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Me()
    {
        var user = await users.FindByIdAsync(User.GetUserId()!);
        return user is null ? NotFound() : Ok(await ToDtoAsync(user));
    }

    // ------------------------------------------------------------------ email і пароль

    /// <summary>Підтвердження email за посиланням з листа (одноразовий токен Identity).</summary>
    [HttpGet("verify-email")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> VerifyEmail([FromQuery] string userId, [FromQuery] string token)
    {
        var user = await users.FindByIdAsync(userId);
        var decoded = IdentityTokenCodec.Decode(token);
        if (user is null || decoded is null)
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid verification link");

        var result = await users.ConfirmEmailAsync(user, decoded);
        if (!result.Succeeded)
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid or expired verification token");

        logger.LogInformation("Email confirmed for user {UserId}", user.Id);
        return Ok(new { message = "Email confirmed. You can sign in now." });
    }

    /// <summary>Повторно надіслати лист підтвердження. Завжди 202 — не розкриваємо, чи існує email.</summary>
    [HttpPost("resend-verification")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> ResendVerification(EmailRequest request, CancellationToken ct)
    {
        var user = await users.FindByEmailAsync(request.Email);
        if (user is { EmailConfirmed: false })
            await SendVerificationAsync(user, ct);
        return Accepted(new { message = "If the account exists and is not confirmed, a new email was sent." });
    }

    /// <summary>Забули пароль: лист з одноразовим токеном скидання. Завжди 202.</summary>
    [HttpPost("forgot-password")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> ForgotPassword(EmailRequest request, CancellationToken ct)
    {
        var user = await users.FindByEmailAsync(request.Email);
        if (user is { EmailConfirmed: true })
        {
            var token = IdentityTokenCodec.Encode(await users.GeneratePasswordResetTokenAsync(user));
            await email.SendAsync(user.Email!, "Reset your SmakoViz password",
                $"{PublicBaseUrl}/reset-password?email={Uri.EscapeDataString(user.Email!)}&token={token}", ct);
        }
        return Accepted(new { message = "If the account exists, a reset link was sent." });
    }

    /// <summary>
    /// Скидання пароля. Токен одноразовий: після успіху змінюється security stamp і той самий токен більше не діє.
    /// Усі refresh-токени відкликаються — вкрадена сесія теж закінчується.
    /// </summary>
    [HttpPost("reset-password")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ResetPassword(ResetPasswordRequest request, CancellationToken ct)
    {
        var user = await users.FindByEmailAsync(request.Email);
        var decoded = IdentityTokenCodec.Decode(request.Token);
        if (user is null || decoded is null)
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid reset token");

        var result = await users.ResetPasswordAsync(user, decoded, request.NewPassword);
        if (!result.Succeeded)
            return IdentityErrors(result);

        await users.ResetAccessFailedCountAsync(user);
        var revoked = await tokens.RevokeAllAsync(user.Id, ClientIp, "Password reset", ct);
        logger.LogInformation("Password reset for user {UserId}; {Count} refresh tokens revoked", user.Id, revoked);
        return Ok(new { message = "Password changed. Sign in with the new password." });
    }

    /// <summary>Зміна пароля автентифікованим користувачем; інші сесії відкликаються.</summary>
    [HttpPost("change-password")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(User.GetUserId()!);
        if (user is null)
            return Unauthorized();

        var result = await users.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
        if (!result.Succeeded)
            return IdentityErrors(result);

        await tokens.RevokeAllAsync(user.Id, ClientIp, "Password changed", ct);
        DeleteRefreshCookie();
        logger.LogInformation("Password changed by user {UserId}", user.Id);
        return NoContent();
    }

    // ------------------------------------------------------------------ helpers

    private string? ClientIp => HttpContext.Connection.RemoteIpAddress?.ToString();

    private string PublicBaseUrl => configuration["Auth:PublicBaseUrl"] ?? "http://localhost:5000";

    private async Task<string> SendVerificationAsync(ApplicationUser user, CancellationToken ct)
    {
        var token = IdentityTokenCodec.Encode(await users.GenerateEmailConfirmationTokenAsync(user));
        var link = $"{PublicBaseUrl}/api/auth/verify-email?userId={user.Id}&token={token}";
        await email.SendAsync(user.Email!, "Confirm your SmakoViz email", link, ct);
        return link;
    }

    private void SetRefreshCookie(TokenPair pair)
        => Response.Cookies.Append(RefreshCookie, pair.RefreshToken, new CookieOptions
        {
            HttpOnly = true,                 // недоступний з JavaScript
            // лише HTTPS; виняток — Development через http://localhost:5000 (інакше HttpClient/PowerShell не повернуть cookie)
            Secure = Request.IsHttps || !environment.IsDevelopment(),
            SameSite = SameSiteMode.Strict,  // не надсилається з чужих сайтів (CSRF)
            Path = "/api/auth",              // cookie йде лише на ендпоінти автентифікації
            Expires = pair.RefreshTokenExpiresAt
        });

    private void DeleteRefreshCookie()
        => Response.Cookies.Delete(RefreshCookie, new CookieOptions
        {
            Path = "/api/auth", Secure = Request.IsHttps || !environment.IsDevelopment(), SameSite = SameSiteMode.Strict
        });

    private async Task<AuthResponse> ToResponseAsync(ApplicationUser user, TokenPair pair)
        => new(pair.AccessToken, "Bearer", jwtOptions.Value.AccessTokenMinutes * 60, pair.AccessTokenExpiresAt,
            await ToDtoAsync(user));

    private async Task<UserDto> ToDtoAsync(ApplicationUser user)
        => new(user.Id, user.UserName!, user.Email!, user.EmailConfirmed, user.FullName,
            [.. await users.GetRolesAsync(user)], user.CreatedAt, user.LastLoginAt,
            user.LockoutEnd > DateTimeOffset.UtcNow);

    private IActionResult InvalidCredentials()
        => Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Invalid credentials",
            detail: "Login or password is incorrect");   // однакова відповідь — не розкриваємо, що саме не так

    private IActionResult IdentityErrors(IdentityResult result)
    {
        foreach (var error in result.Errors)
            ModelState.AddModelError(error.Code, error.Description);
        return ValidationProblem(ModelState);
    }
}
