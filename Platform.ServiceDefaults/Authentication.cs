using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Microsoft.Extensions.Hosting;

/// <summary>
/// Лаб. 09 — єдина автентифікація платформи. Сервіси приймають токени ТРЬОХ постачальників (Identity Provider):
///   • AuthService      — власний Auth Service на ASP.NET Identity (Ч.1): HS256, issuer "smakoviz-auth";
///   • IdentityServer   — Duende IdentityServer (Ч.2): RS256, ключі з /.well-known/openid-configuration (Authority);
///   • Keycloak         — realm "smakoviz" (Ч.3), Aspire-інтеграція AddKeycloakJwtBearer за посиланням на ресурс.
/// Схема "Platform" (policy scheme) дивиться в поле iss токена й передає перевірку потрібній схемі.
/// Аналогія: прохідна бізнес-центру приймає перепустки трьох різних охоронних фірм — охоронець дивиться на логотип
/// (iss) і звіряє перепустку з еталоном саме тієї фірми (підпис, термін дії, для кого видана — audience).
/// </summary>
public static class PlatformAuth
{
    public const string PlatformScheme = "Platform";
    public const string AuthServiceScheme = "AuthService";
    public const string IdentityServerScheme = "IdentityServer";
    public const string KeycloakScheme = "Keycloak";

    /// <summary>Ім'я ресурсу Keycloak в AppHost і назва realm (створює Pulumi, infra/keycloak).</summary>
    public const string KeycloakResource = "keycloak";
    public const string KeycloakRealm = "smakoviz";

    /// <summary>Параметри токенів власного Auth Service (Ч.1). Ключ підпису — секретний параметр AppHost (Jwt__SigningKey).</summary>
    public const string AuthServiceIssuer = "smakoviz-auth";
    public const string AuthServiceAudience = "smakoviz-api";

    /// <summary>Назви claims, однакові для всіх сервісів.</summary>
    public const string SubjectClaim = "sub";
    public const string UserNameClaim = "username";
    public const string RoleClaim = "role";
    public const string PermissionsClaim = "permissions";
    public const string ScopeClaim = "scope";

    /// <summary>Ролі Auth Service.</summary>
    public const string AdminRole = "Admin";
    public const string UserRole = "User";
}

public static class AuthenticationExtensions
{
    /// <summary>
    /// Підключає JWT Bearer для всіх доступних постачальників + авторизацію за дозволами ([RequirePermission]).
    /// </summary>
    /// <param name="audience">
    /// Хто САМЕ має бути одержувачем токена: "orders-api", "products-api", "payments-api", "reviews-api".
    /// null — аудиторія не перевіряється (Gateway: перевіряє підпис/термін, а аудиторію — кінцевий сервіс).
    /// </param>
    public static TBuilder AddPlatformAuthentication<TBuilder>(this TBuilder builder, string? audience)
        where TBuilder : IHostApplicationBuilder
    {
        var configuration = builder.Configuration;
        var identityServerAuthority = configuration["Authentication:IdentityServer:Authority"];
        var keycloakConfigured = configuration.GetSection($"services:{PlatformAuth.KeycloakResource}").Exists();
        var identityServerConfigured = !string.IsNullOrWhiteSpace(identityServerAuthority);

        var signingKey = configuration["Jwt:SigningKey"];
        if (string.IsNullOrWhiteSpace(signingKey) || signingKey.Length < 32)
            signingKey = "dev-only-signing-key-change-me-in-production-0123456789";   // запуск без AppHost

        var authentication = builder.Services
            .AddAuthentication(options =>
            {
                options.DefaultScheme = PlatformAuth.PlatformScheme;
                options.DefaultChallengeScheme = PlatformAuth.PlatformScheme;
            })
            .AddPolicyScheme(PlatformAuth.PlatformScheme, "AuthService | IdentityServer | Keycloak", options =>
                options.ForwardDefaultSelector = context =>
                    SelectScheme(context, identityServerConfigured, keycloakConfigured));

        // ---------- Ч.1: Auth Service (симетричний ключ HS256) ----------
        authentication.AddJwtBearer(PlatformAuth.AuthServiceScheme, options =>
        {
            options.MapInboundClaims = false;   // claims лишаються як у токені: sub, username, role
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidIssuer = PlatformAuth.AuthServiceIssuer,
                ValidAudiences = audience is null ? null : [audience, PlatformAuth.AuthServiceAudience],
                ValidateAudience = audience is not null,
                ValidateIssuer = true,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
                NameClaimType = PlatformAuth.UserNameClaim,
                RoleClaimType = PlatformAuth.RoleClaim,
                ClockSkew = TimeSpan.FromSeconds(30)   // access живе 15 хв — запас за замовчуванням (5 хв) завеликий
            };
        });

        // ---------- Ч.2: Duende IdentityServer (Authority → ключі з discovery-документа) ----------
        if (identityServerConfigured)
        {
            authentication.AddJwtBearer(PlatformAuth.IdentityServerScheme, options =>
            {
                options.Authority = identityServerAuthority;
                options.Audience = audience;   // ApiResource: orders-api, products-api, …
                options.MapInboundClaims = false;
                options.TokenValidationParameters.ValidateAudience = audience is not null;
                options.TokenValidationParameters.NameClaimType = "name";
                options.TokenValidationParameters.RoleClaimType = PlatformAuth.RoleClaim;
                options.TokenValidationParameters.ValidTypes = ["at+jwt", "JWT"];
            });
        }

        // ---------- Ч.3: Keycloak (Aspire.Keycloak.Authentication: Authority = https+http://keycloak/realms/smakoviz) ----------
        if (keycloakConfigured)
        {
            authentication.AddKeycloakJwtBearer(PlatformAuth.KeycloakResource, PlatformAuth.KeycloakRealm,
                PlatformAuth.KeycloakScheme, options =>
                {
                    options.Audience = audience;            // audience-mapper клієнта (Pulumi) додає orders-api / products-api / payments-api
                    options.RequireHttpsMetadata = false;   // локальний Keycloak на http://localhost:8080
                    options.MapInboundClaims = false;
                    options.TokenValidationParameters.ValidateAudience = audience is not null;
                    options.TokenValidationParameters.NameClaimType = "preferred_username";
                    options.TokenValidationParameters.RoleClaimType = "roles";
                });
        }

        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<IAuthorizationHandler, PermissionAuthorizationHandler>();
        return builder;
    }

    /// <summary>
    /// Політики за scope (Ч.2, токени IdentityServer): "scope:orders.read" вимагає scope orders.read у токені.
    /// Використовуються на gRPC-сервісах, які викликає Aggregator з токеном Client Credentials.
    /// </summary>
    public static IServiceCollection AddScopePolicies(this IServiceCollection services, params string[] scopes)
    {
        services.AddAuthorization(options =>
        {
            foreach (var scope in scopes)
                options.AddPolicy(ScopePolicy(scope), policy => policy
                    .RequireAuthenticatedUser()
                    .RequireAssertion(context => PermissionAuthorizationHandler.HasScope(context.User, scope)));
        });
        return services;
    }

    public static string ScopePolicy(string scope) => $"scope:{scope}";

    /// <summary>Вибір схеми за issuer — без перевірки підпису (її зробить обрана схема).</summary>
    private static string SelectScheme(HttpContext context, bool identityServerConfigured, bool keycloakConfigured)
    {
        var header = context.Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return PlatformAuth.AuthServiceScheme;   // токена немає → 401 від будь-якої схеми

        var token = header["Bearer ".Length..].Trim();
        var handler = new JsonWebTokenHandler();
        if (!handler.CanReadToken(token))
            return PlatformAuth.AuthServiceScheme;

        var issuer = handler.ReadJsonWebToken(token).Issuer ?? "";
        if (issuer == PlatformAuth.AuthServiceIssuer)
            return PlatformAuth.AuthServiceScheme;
        if (keycloakConfigured && issuer.Contains("/realms/", StringComparison.OrdinalIgnoreCase))
            return PlatformAuth.KeycloakScheme;
        return identityServerConfigured ? PlatformAuth.IdentityServerScheme : PlatformAuth.AuthServiceScheme;
    }
}

// ====================================================================== Permission-based авторизація (Ч.3)

/// <summary>
/// Вимога «потрібен дозвіл resource:scope», напр. "orders:read", "payments:create".
/// Матриця дозволів (хто що може) живе в Keycloak (Pulumi, infra/keycloak/PermissionMatrix.cs).
/// </summary>
public sealed class PermissionRequirement(string permission) : IAuthorizationRequirement
{
    public string Permission { get; } = permission;
    public string Resource { get; } = permission.Split(':')[0];
    public string Scope { get; } = permission.Contains(':') ? permission.Split(':')[1] : "";
}

/// <summary>
/// [RequirePermission("orders:read")] на контролері чи дії. Атрибут сам несе вимогу (IAuthorizationRequirementData),
/// тож не треба реєструвати окрему політику на кожен дозвіл. Кілька атрибутів — усі мають виконатися (AND).
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
public sealed class RequirePermissionAttribute(string permission) : AuthorizeAttribute, IAuthorizationRequirementData
{
    public string Permission { get; } = permission;

    public IEnumerable<IAuthorizationRequirement> GetRequirements()
    {
        yield return new PermissionRequirement(Permission);
    }
}

/// <summary>
/// Читає дозволи з токена будь-якого з трьох постачальників:
///   1) Keycloak — claim authorization.permissions (mapper клієнтських ролей, Pulumi) або RPT-формат
///      {"authorization":{"permissions":[{"rsname":"orders","scopes":["read"]}]}};
///   2) Auth Service — claims "permissions" (видаються за роллю);
///   3) IdentityServer — scope: orders.read (читання) / orders.write (create, update, delete);
///   4) роль admin / Admin — усі дозволи.
/// Відмова логується з потрібним дозволом і користувачем (без токена).
/// </summary>
public sealed class PermissionAuthorizationHandler(ILogger<PermissionAuthorizationHandler> logger)
    : AuthorizationHandler<PermissionRequirement>
{
    private static readonly string[] WriteScopes = ["create", "update", "delete"];

    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        var user = context.User;
        if (user.Identity?.IsAuthenticated != true)
            return Task.CompletedTask;

        if (IsAdmin(user) || GetPermissions(user).Contains(requirement.Permission, StringComparer.OrdinalIgnoreCase)
            || HasScope(user, $"{requirement.Resource}.{requirement.Scope}")
            || (WriteScopes.Contains(requirement.Scope) && HasScope(user, $"{requirement.Resource}.write")))
        {
            context.Succeed(requirement);
        }
        else
        {
            logger.LogWarning("Permission {Permission} denied for {User} (sub {Subject})", requirement.Permission,
                user.Identity?.Name, user.FindFirst(PlatformAuth.SubjectClaim)?.Value);
        }

        return Task.CompletedTask;
    }

    public static bool IsAdmin(ClaimsPrincipal user)
        => user.Claims.Any(c => c.Type is PlatformAuth.RoleClaim or "roles" or ClaimTypes.Role
                                && string.Equals(c.Value, "admin", StringComparison.OrdinalIgnoreCase))
           || RealmRoles(user).Contains("admin", StringComparer.OrdinalIgnoreCase);

    public static bool HasScope(ClaimsPrincipal user, string scope)
        => user.FindAll(PlatformAuth.ScopeClaim)
            .SelectMany(c => c.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Contains(scope, StringComparer.OrdinalIgnoreCase);

    /// <summary>Усі дозволи з токена у форматі resource:scope.</summary>
    public static IReadOnlyCollection<string> GetPermissions(ClaimsPrincipal user)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var claim in user.FindAll(PlatformAuth.PermissionsClaim).Concat(user.FindAll("authorization.permissions")))
            AddFromValue(result, claim.Value);

        // вкладений JSON: {"authorization":{"permissions":[...]}} (claim з крапкою в імені Keycloak робить вкладеним)
        foreach (var claim in user.FindAll("authorization"))
        {
            try
            {
                using var json = JsonDocument.Parse(claim.Value);
                if (json.RootElement.ValueKind == JsonValueKind.Object
                    && json.RootElement.TryGetProperty("permissions", out var permissions))
                    AddFromElement(result, permissions);
            }
            catch (JsonException)
            {
                // не JSON — ігноруємо
            }
        }

        return result;
    }

    private static void AddFromValue(HashSet<string> result, string value)
    {
        if (value.TrimStart().StartsWith('[') || value.TrimStart().StartsWith('{'))
        {
            try
            {
                using var json = JsonDocument.Parse(value);
                AddFromElement(result, json.RootElement);
                return;
            }
            catch (JsonException)
            {
                // звичайний рядок
            }
        }
        result.Add(value);
    }

    private static void AddFromElement(HashSet<string> result, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray()) AddFromElement(result, item);
                break;
            case JsonValueKind.String:
                result.Add(element.GetString()!);
                break;
            case JsonValueKind.Object:
                // RPT Keycloak: {"rsname":"orders","scopes":["read","create"]}
                var resource = element.TryGetProperty("rsname", out var rs) ? rs.GetString() : null;
                if (resource is not null && element.TryGetProperty("scopes", out var scopes)
                    && scopes.ValueKind == JsonValueKind.Array)
                {
                    foreach (var scope in scopes.EnumerateArray())
                        result.Add($"{resource.Replace("-api", "")}:{scope.GetString()}");
                }
                break;
        }
    }

    /// <summary>Ролі realm Keycloak: {"realm_access":{"roles":["admin", ...]}}.</summary>
    private static IEnumerable<string> RealmRoles(ClaimsPrincipal user)
    {
        foreach (var claim in user.FindAll("realm_access"))
        {
            List<string> roles = [];
            try
            {
                using var json = JsonDocument.Parse(claim.Value);
                if (json.RootElement.TryGetProperty("roles", out var array) && array.ValueKind == JsonValueKind.Array)
                    roles.AddRange(array.EnumerateArray().Select(r => r.GetString() ?? ""));
            }
            catch (JsonException)
            {
                // ігноруємо
            }

            foreach (var role in roles) yield return role;
        }
    }
}

/// <summary>Доступ до поточного користувача з claims (для бізнес-логіки та аудиту).</summary>
public static class ClaimsPrincipalExtensions
{
    public static string? GetUserId(this ClaimsPrincipal user) => user.FindFirst(PlatformAuth.SubjectClaim)?.Value;

    /// <summary>username (Auth Service) / preferred_username (Keycloak) / name (IdentityServer) / client_id (сервісний токен).</summary>
    public static string GetUserName(this ClaimsPrincipal user)
        => user.FindFirst(PlatformAuth.UserNameClaim)?.Value
           ?? user.FindFirst("preferred_username")?.Value
           ?? user.FindFirst("name")?.Value
           ?? user.FindFirst("client_id")?.Value
           ?? "anonymous";
}
