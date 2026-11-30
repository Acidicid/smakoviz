using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Auth.Api.Data;

/// <summary>Користувач Auth Service. Базові поля (email, хеш пароля, lockout…) — з IdentityUser.</summary>
public class ApplicationUser : IdentityUser
{
    public string? FullName { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastLoginAt { get; set; }

    public List<RefreshToken> RefreshTokens { get; set; } = [];
}

/// <summary>
/// Refresh-токен. У БД зберігається лише SHA-256 ХЕШ (як пароль): навіть з дампом бази токен не використати.
/// Ротація: при кожному оновленні старий відкликається (RevokedAt, ReplacedByTokenId) і видається новий.
/// Аналогія: одноразовий талон у гардеробі — віддаєш старий, отримуєш новий; хтось прийшов зі старим ⇒ крадіжка.
/// </summary>
public class RefreshToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string UserId { get; set; } = "";
    public ApplicationUser? User { get; set; }

    public string TokenHash { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAt { get; set; }
    public string? CreatedByIp { get; set; }

    public DateTime? RevokedAt { get; set; }
    public string? RevokedByIp { get; set; }
    public string? RevokedReason { get; set; }
    public Guid? ReplacedByTokenId { get; set; }

    public bool IsExpired => DateTime.UtcNow >= ExpiresAt;
    public bool IsRevoked => RevokedAt is not null;
    public bool IsActive => !IsRevoked && !IsExpired;
}

/// <summary>Окрема база IdentityDb (SmakoViz_Identity): таблиці AspNet* + RefreshTokens.</summary>
public class AuthDbContext(DbContextOptions<AuthDbContext> options) : IdentityDbContext<ApplicationUser>(options)
{
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);   // схема ASP.NET Identity

        builder.Entity<ApplicationUser>(user =>
        {
            user.Property(u => u.FullName).HasMaxLength(150);
            user.HasMany(u => u.RefreshTokens).WithOne(t => t.User).HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<RefreshToken>(token =>
        {
            token.ToTable("RefreshTokens");
            token.HasKey(t => t.Id);
            token.Property(t => t.TokenHash).HasMaxLength(64).IsRequired();
            token.HasIndex(t => t.TokenHash).IsUnique();
            token.HasIndex(t => new { t.UserId, t.RevokedAt });
            token.Property(t => t.CreatedByIp).HasMaxLength(45);
            token.Property(t => t.RevokedByIp).HasMaxLength(45);
            token.Property(t => t.RevokedReason).HasMaxLength(100);
            token.Ignore(t => t.IsActive);
            token.Ignore(t => t.IsExpired);
            token.Ignore(t => t.IsRevoked);
        });
    }
}

/// <summary>Для dotnet ef migrations: створює контекст без запуску застосунку (рядок підключення не використовується).</summary>
public sealed class AuthDbContextDesignFactory : IDesignTimeDbContextFactory<AuthDbContext>
{
    public AuthDbContext CreateDbContext(string[] args)
        => new(new DbContextOptionsBuilder<AuthDbContext>()
            .UseSqlServer("Server=localhost;Database=SmakoViz_Identity;Trusted_Connection=True;TrustServerCertificate=True")
            .Options);
}
