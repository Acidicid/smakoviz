using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Platform.IdentityServer.Data;

/// <summary>Користувач IdentityServer (окремий від Auth Service — це інший підхід до тієї ж задачі).</summary>
public class ApplicationUser : IdentityUser
{
    public string? FullName { get; set; }
}

/// <summary>
/// Контекст ASP.NET Identity в базі IdentityServerDb. Разом з ConfigurationDbContext і PersistedGrantDbContext
/// (Duende.IdentityServer.EntityFramework) — три контексти, три набори міграцій (create-migrations.ps1).
/// </summary>
public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : IdentityDbContext<ApplicationUser>(options);
