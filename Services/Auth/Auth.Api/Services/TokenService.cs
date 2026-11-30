using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Auth.Api.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Auth.Api.Services;

/// <summary>Налаштування токенів (секція "Jwt"). Ключ підпису приходить з AppHost (секретний параметр jwt-signing-key).</summary>
public sealed class JwtOptions
{
    public string Issuer { get; set; } = PlatformAuth.AuthServiceIssuer;
    public string Audience { get; set; } = PlatformAuth.AuthServiceAudience;
    public string SigningKey { get; set; } = "";
    public int AccessTokenMinutes { get; set; } = 15;
    public int RefreshTokenDays { get; set; } = 7;
}

public sealed record TokenPair(string AccessToken, DateTime AccessTokenExpiresAt, string RefreshToken, DateTime RefreshTokenExpiresAt);

public enum RefreshFailure { None, NotFound, Expired, Reused, UserBlocked }

public sealed record RefreshResult(TokenPair? Tokens, ApplicationUser? User, RefreshFailure Failure);

/// <summary>
/// JWT-сервіс. Access-токен (15 хв): claims sub, username, email, role(s), permissions, jti.
/// Refresh-токен (7 днів): випадкові 64 байти, у БД — хеш, з датами створення/закінчення/відкликання.
/// Ротація з виявленням повторного використання (reuse detection): якщо пред'явлено ВЖЕ відкликаний токен —
/// його, ймовірно, вкрали, тож відкликаються ВСІ активні токени користувача.
/// </summary>
public sealed class TokenService(
    AuthDbContext db,
    UserManager<ApplicationUser> users,
    IOptions<JwtOptions> options,
    ILogger<TokenService> logger)
{
    /// <summary>
    /// Дозволи за ролями Auth Service — у форматі resource:scope, як і в Keycloak (ті самі [RequirePermission] у сервісах).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string[]> RolePermissions = new Dictionary<string, string[]>
    {
        [PlatformAuth.AdminRole] =
        [
            "orders:read", "orders:create", "orders:update", "orders:delete",
            "products:read", "products:create", "products:update", "products:delete",
            "payments:read", "payments:create", "payments:update", "payments:delete",
            "reviews:read", "reviews:create", "reviews:update", "reviews:delete"
        ],
        [PlatformAuth.UserRole] = ["orders:read", "orders:create", "products:read", "reviews:read", "reviews:create"]
    };

    private readonly JwtOptions _options = options.Value;

    public async Task<TokenPair> IssueAsync(ApplicationUser user, string? ip, CancellationToken ct)
    {
        var (accessToken, accessExpires) = await CreateAccessTokenAsync(user);
        var (refreshToken, entity) = CreateRefreshToken(user.Id, ip);
        db.RefreshTokens.Add(entity);
        await db.SaveChangesAsync(ct);
        return new TokenPair(accessToken, accessExpires, refreshToken, entity.ExpiresAt);
    }

    /// <summary>Оновлення пари токенів з ротацією: старий refresh відкликається, видається новий.</summary>
    public async Task<RefreshResult> RefreshAsync(string refreshToken, string? ip, CancellationToken ct)
    {
        var existing = await db.RefreshTokens.Include(t => t.User)
            .SingleOrDefaultAsync(t => t.TokenHash == Hash(refreshToken), ct);

        if (existing?.User is null)
            return new RefreshResult(null, null, RefreshFailure.NotFound);

        if (existing.IsRevoked)
        {
            // повторне використання відкликаного токена → компрометація: «гасимо» всі сесії користувача
            var revoked = await RevokeAllAsync(existing.UserId, ip, "Reuse of revoked refresh token", ct);
            logger.LogWarning("Refresh token reuse detected for user {UserId}; revoked {Count} active tokens", existing.UserId, revoked);
            return new RefreshResult(null, existing.User, RefreshFailure.Reused);
        }

        if (existing.IsExpired)
            return new RefreshResult(null, existing.User, RefreshFailure.Expired);

        if (existing.User.LockoutEnd > DateTimeOffset.UtcNow)
            return new RefreshResult(null, existing.User, RefreshFailure.UserBlocked);

        var (newRefresh, newEntity) = CreateRefreshToken(existing.UserId, ip);
        existing.RevokedAt = DateTime.UtcNow;
        existing.RevokedByIp = ip;
        existing.RevokedReason = "Rotated";
        existing.ReplacedByTokenId = newEntity.Id;
        db.RefreshTokens.Add(newEntity);
        await db.SaveChangesAsync(ct);

        var (accessToken, accessExpires) = await CreateAccessTokenAsync(existing.User);
        logger.LogInformation("Refresh token rotated for user {UserId}", existing.UserId);
        return new RefreshResult(new TokenPair(accessToken, accessExpires, newRefresh, newEntity.ExpiresAt), existing.User,
            RefreshFailure.None);
    }

    /// <summary>Відкликати один токен. null — не знайдено або чужий (якщо ownerId задано).</summary>
    public async Task<bool> RevokeAsync(string refreshToken, string? ownerId, string? ip, string reason, CancellationToken ct)
    {
        var token = await db.RefreshTokens.SingleOrDefaultAsync(t => t.TokenHash == Hash(refreshToken), ct);
        if (token is null || (ownerId is not null && token.UserId != ownerId) || !token.IsActive)
            return false;

        token.RevokedAt = DateTime.UtcNow;
        token.RevokedByIp = ip;
        token.RevokedReason = reason;
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Відкликати всі активні токени (зміна/скидання пароля, «вийти з усіх пристроїв», видалення).</summary>
    public async Task<int> RevokeAllAsync(string userId, string? ip, string reason, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var active = await db.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAt == null && t.ExpiresAt > now)
            .ToListAsync(ct);

        foreach (var token in active)
        {
            token.RevokedAt = now;
            token.RevokedByIp = ip;
            token.RevokedReason = reason;
        }

        await db.SaveChangesAsync(ct);
        return active.Count;
    }

    private async Task<(string Token, DateTime ExpiresAt)> CreateAccessTokenAsync(ApplicationUser user)
    {
        var roles = await users.GetRolesAsync(user);
        var expires = DateTime.UtcNow.AddMinutes(_options.AccessTokenMinutes);

        var claims = new List<Claim>
        {
            new(PlatformAuth.SubjectClaim, user.Id),
            new(PlatformAuth.UserNameClaim, user.UserName ?? ""),
            new(JwtRegisteredClaimNames.Email, user.Email ?? ""),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
        };
        claims.AddRange(roles.Select(role => new Claim(PlatformAuth.RoleClaim, role)));
        claims.AddRange(roles
            .SelectMany(role => RolePermissions.TryGetValue(role, out var permissions) ? permissions : [])
            .Distinct()
            .Select(permission => new Claim(PlatformAuth.PermissionsClaim, permission)));

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = _options.Issuer,
            Audience = _options.Audience,
            Subject = new ClaimsIdentity(claims),
            IssuedAt = DateTime.UtcNow,
            NotBefore = DateTime.UtcNow,
            Expires = expires,
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_options.SigningKey)), SecurityAlgorithms.HmacSha256)
        };

        return (new JsonWebTokenHandler().CreateToken(descriptor), expires);
    }

    private (string Token, RefreshToken Entity) CreateRefreshToken(string userId, string? ip)
    {
        var token = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(64));
        var entity = new RefreshToken
        {
            UserId = userId,
            TokenHash = Hash(token),
            ExpiresAt = DateTime.UtcNow.AddDays(_options.RefreshTokenDays),
            CreatedByIp = ip
        };
        return (token, entity);
    }

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
