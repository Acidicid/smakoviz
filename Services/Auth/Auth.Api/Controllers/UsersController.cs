using Auth.Api.Contracts;
using Auth.Api.Data;
using Auth.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Auth.Api.Controllers;

/// <summary>
/// Керування користувачами. Два рівні доступу:
///   • admin-ендпоінти — [Authorize(Roles = "Admin")];
///   • owner-ендпоінти — користувач бачить і змінює лише СЕБЕ: userId з маршруту звіряється з claim sub токена
///     (адміністратор має доступ до всіх).
/// </summary>
[ApiController]
[Route("api/users")]
[Authorize]
[Produces("application/json")]
public class UsersController(
    UserManager<ApplicationUser> users,
    RoleManager<IdentityRole> roles,
    TokenService tokens,
    ILogger<UsersController> logger) : ControllerBase
{
    /// <summary>Список користувачів (лише Admin).</summary>
    [HttpGet]
    [Authorize(Roles = PlatformAuth.AdminRole)]
    [ProducesResponseType<IReadOnlyList<UserDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAll([FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var list = await users.Users.AsNoTracking().OrderBy(u => u.UserName)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        Response.Headers["X-Total-Count"] = (await users.Users.CountAsync(ct)).ToString();

        var result = new List<UserDto>();
        foreach (var user in list)
            result.Add(await ToDtoAsync(user));
        return Ok(result);
    }

    /// <summary>Профіль користувача: власник або Admin.</summary>
    [HttpGet("{id}")]
    [ProducesResponseType<UserDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(string id)
    {
        if (!IsOwnerOrAdmin(id))
            return Forbid();

        var user = await users.FindByIdAsync(id);
        return user is null ? NotFoundUser(id) : Ok(await ToDtoAsync(user));
    }

    /// <summary>Оновити профіль: власник або Admin.</summary>
    [HttpPut("{id}")]
    [ProducesResponseType<UserDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> UpdateProfile(string id, UpdateProfileRequest request)
    {
        if (!IsOwnerOrAdmin(id))
            return Forbid();

        var user = await users.FindByIdAsync(id);
        if (user is null)
            return NotFoundUser(id);

        user.FullName = request.FullName;
        await users.UpdateAsync(user);
        return Ok(await ToDtoAsync(user));
    }

    /// <summary>Призначити ролі (лише Admin). Нові ролі потраплять у токен після наступного refresh.</summary>
    [HttpPut("{id}/roles")]
    [Authorize(Roles = PlatformAuth.AdminRole)]
    [ProducesResponseType<UserDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> SetRoles(string id, SetRolesRequest request)
    {
        var user = await users.FindByIdAsync(id);
        if (user is null)
            return NotFoundUser(id);

        foreach (var role in request.Roles)
        {
            if (!await roles.RoleExistsAsync(role))
            {
                ModelState.AddModelError(nameof(request.Roles), $"Role '{role}' does not exist");
                return ValidationProblem(ModelState);
            }
        }

        var current = await users.GetRolesAsync(user);
        await users.RemoveFromRolesAsync(user, current.Except(request.Roles));
        await users.AddToRolesAsync(user, request.Roles.Except(current));
        logger.LogInformation("Roles of user {UserId} set to {Roles} by admin {AdminId}", id, request.Roles, User.GetUserId());
        return Ok(await ToDtoAsync(user));
    }

    /// <summary>Заблокувати користувача (лише Admin): lockout + відкликання всіх refresh-токенів.</summary>
    [HttpPost("{id}/lock")]
    [Authorize(Roles = PlatformAuth.AdminRole)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Lock(string id, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(id);
        if (user is null)
            return NotFoundUser(id);

        await users.SetLockoutEnabledAsync(user, true);
        await users.SetLockoutEndDateAsync(user, DateTimeOffset.MaxValue);
        await tokens.RevokeAllAsync(id, HttpContext.Connection.RemoteIpAddress?.ToString(), "Locked by admin", ct);
        logger.LogInformation("User {UserId} locked by admin {AdminId}", id, User.GetUserId());
        return NoContent();
    }

    /// <summary>Розблокувати (лише Admin).</summary>
    [HttpPost("{id}/unlock")]
    [Authorize(Roles = PlatformAuth.AdminRole)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Unlock(string id)
    {
        var user = await users.FindByIdAsync(id);
        if (user is null)
            return NotFoundUser(id);

        await users.SetLockoutEndDateAsync(user, null);
        await users.ResetAccessFailedCountAsync(user);
        return NoContent();
    }

    /// <summary>Видалити користувача (лише Admin; себе видалити не можна).</summary>
    [HttpDelete("{id}")]
    [Authorize(Roles = PlatformAuth.AdminRole)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(string id)
    {
        if (id == User.GetUserId())
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "You cannot delete yourself");

        var user = await users.FindByIdAsync(id);
        if (user is null)
            return NotFoundUser(id);

        await users.DeleteAsync(user);   // RefreshTokens видаляються каскадно
        logger.LogInformation("User {UserId} deleted by admin {AdminId}", id, User.GetUserId());
        return NoContent();
    }

    private bool IsOwnerOrAdmin(string id) => User.IsInRole(PlatformAuth.AdminRole) || User.GetUserId() == id;

    private IActionResult NotFoundUser(string id)
        => Problem(statusCode: StatusCodes.Status404NotFound, title: "User not found", detail: $"User {id} not found");

    private async Task<UserDto> ToDtoAsync(ApplicationUser user)
        => new(user.Id, user.UserName!, user.Email!, user.EmailConfirmed, user.FullName,
            [.. await users.GetRolesAsync(user)], user.CreatedAt, user.LastLoginAt,
            user.LockoutEnd > DateTimeOffset.UtcNow);
}
