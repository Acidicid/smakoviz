using System.ComponentModel.DataAnnotations;

namespace Auth.Api.Contracts;

public sealed record RegisterRequest(
    [Required, EmailAddress, MaxLength(256)] string Email,
    [Required, MinLength(3), MaxLength(50), RegularExpression("^[a-zA-Z0-9._-]+$")] string UserName,
    [Required] string Password,
    [MaxLength(150)] string? FullName);

/// <summary>Вхід: Login — email або ім'я користувача.</summary>
public sealed record LoginRequest([Required] string Login, [Required] string Password);

/// <summary>Refresh-токен береться з HttpOnly cookie; поле в тілі — для клієнтів без cookie (Postman, мобільні).</summary>
public sealed record RefreshTokenRequest(string? RefreshToken);

public sealed record EmailRequest([Required, EmailAddress] string Email);

public sealed record ResetPasswordRequest([Required, EmailAddress] string Email, [Required] string Token, [Required] string NewPassword);

public sealed record ChangePasswordRequest([Required] string CurrentPassword, [Required] string NewPassword);

/// <summary>Відповідь login / refresh-token: access-токен у ТІЛІ, refresh — лише в HttpOnly cookie.</summary>
public sealed record AuthResponse(string AccessToken, string TokenType, int ExpiresIn, DateTime ExpiresAt, UserDto User);

public sealed record UserDto(string Id, string UserName, string Email, bool EmailConfirmed, string? FullName,
    IReadOnlyList<string> Roles, DateTime CreatedAt, DateTime? LastLoginAt, bool IsLockedOut);

public sealed record UpdateProfileRequest([MaxLength(150)] string? FullName);

public sealed record SetRolesRequest([Required] IReadOnlyList<string> Roles);

public sealed record RegisterResponse(string UserId, string Message, string? VerificationLink);
