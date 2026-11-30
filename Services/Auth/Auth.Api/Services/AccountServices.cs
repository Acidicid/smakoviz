using System.Text;
using Auth.Api.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;

namespace Auth.Api.Services;

/// <summary>Відправка листів (підтвердження email, скидання пароля).</summary>
public interface IAccountEmailSender
{
    Task SendAsync(string email, string subject, string link, CancellationToken ct);
}

/// <summary>
/// Навчальна реалізація: лист «надсилається» в лог (Dashboard → Structured logs) — посилання звідти можна відкрити.
/// У продакшені тут був би SMTP / SendGrid; інтерфейс лишається тим самим.
/// </summary>
public sealed class LoggingEmailSender(ILogger<LoggingEmailSender> logger) : IAccountEmailSender
{
    public Task SendAsync(string email, string subject, string link, CancellationToken ct)
    {
        logger.LogInformation("EMAIL to {Email}: {Subject} → {Link}", email, subject, link);
        return Task.CompletedTask;
    }
}

/// <summary>Одноразові токени Identity в URL: Base64Url, бо в «сирих» токенах є + / =.</summary>
public static class IdentityTokenCodec
{
    public static string Encode(string token) => WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));

    public static string? Decode(string encoded)
    {
        try
        {
            return Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(encoded));
        }
        catch (FormatException)
        {
            return null;
        }
    }
}

/// <summary>
/// Ролі User / Admin створюються при старті (ідемпотентно). У Development — ще й тестові користувачі з підтвердженим email:
/// адміністратор і звичайний користувач (облікові дані — appsettings.Development.json, секція Seed).
/// </summary>
public static class IdentitySeeder
{
    public static async Task SeedAsync(IServiceProvider services, IConfiguration configuration, bool seedUsers, ILogger logger)
    {
        var roles = services.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var role in new[] { PlatformAuth.UserRole, PlatformAuth.AdminRole })
        {
            if (!await roles.RoleExistsAsync(role))
            {
                await roles.CreateAsync(new IdentityRole(role));
                logger.LogInformation("Role {Role} created", role);
            }
        }

        if (!seedUsers)
            return;

        var users = services.GetRequiredService<UserManager<ApplicationUser>>();
        await EnsureUserAsync(users, configuration["Seed:AdminEmail"], configuration["Seed:AdminPassword"],
            [PlatformAuth.UserRole, PlatformAuth.AdminRole], logger);
        await EnsureUserAsync(users, configuration["Seed:UserEmail"], configuration["Seed:UserPassword"],
            [PlatformAuth.UserRole], logger);
    }

    private static async Task EnsureUserAsync(UserManager<ApplicationUser> users, string? email, string? password,
        string[] roles, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password) || await users.FindByEmailAsync(email) is not null)
            return;

        var user = new ApplicationUser { UserName = email.Split('@')[0], Email = email, EmailConfirmed = true };
        var result = await users.CreateAsync(user, password);
        if (!result.Succeeded)
        {
            logger.LogWarning("Seed user {Email} not created: {Errors}", email, string.Join("; ", result.Errors.Select(e => e.Description)));
            return;
        }

        await users.AddToRolesAsync(user, roles);
        logger.LogInformation("Seed user {UserName} created with roles {Roles}", user.UserName, roles);
    }
}
