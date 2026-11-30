using System.Security.Claims;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Mappers;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Platform.IdentityServer.Data;

namespace Platform.IdentityServer;

/// <summary>
/// Старт: міграції ТРЬОХ контекстів → конфігурація (clients, scopes, resources) у Configuration store, якщо порожньо →
/// тестові користувачі alice (Admin) і bob (User).
/// </summary>
public static class SeedData
{
    public static async Task InitializeAsync(WebApplication app)
    {
        using var scope = app.Services.CreateScope();
        var services = scope.ServiceProvider;
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("SeedData");

        // міграції ТРЬОХ контекстів (create-migrations.ps1) в одній базі IdentityServerDb
        await DatabaseMigrator.MigrateOrCreateAsync(services.GetRequiredService<ApplicationDbContext>(), logger);      // ASP.NET Identity
        await DatabaseMigrator.MigrateOrCreateAsync(services.GetRequiredService<PersistedGrantDbContext>(), logger);   // Operational store
        var configuration = services.GetRequiredService<ConfigurationDbContext>();
        await DatabaseMigrator.MigrateOrCreateAsync(configuration, logger);                                            // Configuration store

        if (!await configuration.Clients.AnyAsync())
        {
            foreach (var client in Config.Clients(app.Configuration))
                configuration.Clients.Add(client.ToEntity());
            logger.LogInformation("IdentityServer clients seeded");
        }
        if (!await configuration.IdentityResources.AnyAsync())
            configuration.IdentityResources.AddRange(Config.IdentityResources.Select(r => r.ToEntity()));
        if (!await configuration.ApiScopes.AnyAsync())
            configuration.ApiScopes.AddRange(Config.ApiScopes.Select(s => s.ToEntity()));
        if (!await configuration.ApiResources.AnyAsync())
            configuration.ApiResources.AddRange(Config.ApiResources.Select(r => r.ToEntity()));
        await configuration.SaveChangesAsync();

        var roles = services.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var role in new[] { "Admin", "User" })
            if (!await roles.RoleExistsAsync(role))
                await roles.CreateAsync(new IdentityRole(role));

        var users = services.GetRequiredService<UserManager<ApplicationUser>>();
        await EnsureUserAsync(users, "alice", "alice@smakoviz.local", "Alice#2026", "Аліса (адміністратор)", "Admin", logger);
        await EnsureUserAsync(users, "bob", "bob@smakoviz.local", "Bobby#2026", "Богдан (користувач)", "User", logger);
    }

    private static async Task EnsureUserAsync(UserManager<ApplicationUser> users, string userName, string email, string password,
        string fullName, string role, ILogger logger)
    {
        if (await users.FindByNameAsync(userName) is not null)
            return;

        var user = new ApplicationUser { UserName = userName, Email = email, EmailConfirmed = true, FullName = fullName };
        var result = await users.CreateAsync(user, password);
        if (!result.Succeeded)
        {
            logger.LogWarning("User {UserName} not created: {Errors}", userName, string.Join("; ", result.Errors.Select(e => e.Description)));
            return;
        }

        await users.AddToRoleAsync(user, role);
        await users.AddClaimAsync(user, new Claim("name", fullName));
        logger.LogInformation("IdentityServer user {UserName} created with role {Role}", userName, role);
    }
}
