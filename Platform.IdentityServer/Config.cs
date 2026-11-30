using Duende.IdentityServer;
using Duende.IdentityServer.Models;

namespace Platform.IdentityServer;

/// <summary>
/// Що захищає IdentityServer і хто може отримувати токени. При першому старті записується в Configuration store (БД),
/// далі IdentityServer читає з БД (SeedData).
///
/// Аналогія: IdentityServer — паспортний стіл. ApiResource — «установа» (orders-api), ApiScope — «що саме дозволено
/// в установі» (orders.read / orders.write), Client — «хто приходить по документ» і яким способом (grant type).
/// </summary>
public static class Config
{
    public static IEnumerable<IdentityResource> IdentityResources =>
    [
        new IdentityResources.OpenId(),
        new IdentityResources.Profile(),
        new IdentityResources.Email(),
        new IdentityResource("roles", "Ролі користувача", ["role"])
    ];

    /// <summary>Scopes: читання й запис для кожного сервісу.</summary>
    public static IEnumerable<ApiScope> ApiScopes =>
    [
        new("orders.read", "Читання замовлень"),
        new("orders.write", "Створення й зміна замовлень"),
        new("products.read", "Читання меню"),
        new("products.write", "Зміна меню"),
        new("reviews.read", "Читання відгуків"),
        new("reviews.write", "Створення відгуків"),
        new("payments.read", "Читання платежів"),
        new("payments.write", "Проведення платежів")
    ];

    /// <summary>
    /// ApiResources = аудиторії (claim aud). Назви збігаються з Audience у сервісах (AddPlatformAuthentication)
    /// і з resource servers у Keycloak — один і той самий сервіс має одне ім'я незалежно від постачальника токенів.
    /// </summary>
    public static IEnumerable<ApiResource> ApiResources =>
    [
        new("orders-api", "SmakoViz Delivery (orders)") { Scopes = { "orders.read", "orders.write" }, UserClaims = { "role", "name" } },
        new("products-api", "SmakoViz Menu (products)") { Scopes = { "products.read", "products.write" }, UserClaims = { "role", "name" } },
        new("reviews-api", "SmakoViz Reviews") { Scopes = { "reviews.read", "reviews.write" }, UserClaims = { "role", "name" } },
        new("payments-api", "SmakoViz Payments") { Scopes = { "payments.read", "payments.write" }, UserClaims = { "role", "name" } }
    ];

    private static readonly string[] AllApiScopes =
        ["orders.read", "orders.write", "products.read", "products.write", "reviews.read", "reviews.write", "payments.read", "payments.write"];

    /// <summary>Swagger UI сервісів (localhost-порти з launchSettings).</summary>
    private static readonly string[] SwaggerOrigins =
        ["https://localhost:7080", "http://localhost:5080", "https://localhost:7090", "http://localhost:5090",
         "https://localhost:7100", "http://localhost:5100", "http://localhost:5120"];

    public static IEnumerable<Client> Clients(IConfiguration configuration) =>
    [
        // 1) postman — Authorization Code (+ PKCE): людина входить на сторінці логіну IdentityServer,
        //    Postman отримує code і обмінює його на токени (з client secret — це «конфіденційний» клієнт)
        new Client
        {
            ClientId = "postman",
            ClientName = "Postman (Authorization Code)",
            AllowedGrantTypes = GrantTypes.Code,
            RequirePkce = true,
            ClientSecrets = { new Secret((configuration["IdentityServer:PostmanSecret"] ?? "postman-dev-secret").Sha256()) },
            RedirectUris = { "https://oauth.pstmn.io/v1/callback" },
            PostLogoutRedirectUris = { "https://oauth.pstmn.io/v1/callback" },
            AllowedScopes = [IdentityServerConstants.StandardScopes.OpenId, IdentityServerConstants.StandardScopes.Profile, "roles", .. AllApiScopes],
            AllowOfflineAccess = true,     // refresh_token
            RequireConsent = false,
            AccessTokenLifetime = 900      // 15 хв
        },

        // 2) aggregator — Client Credentials: сервіс-до-сервісу, БЕЗ користувача. Лише читання трьох сервісів.
        new Client
        {
            ClientId = "aggregator",
            ClientName = "SmakoViz Aggregator (machine-to-machine)",
            AllowedGrantTypes = GrantTypes.ClientCredentials,
            ClientSecrets = { new Secret((configuration["IdentityServer:AggregatorSecret"] ?? "aggregator-dev-secret").Sha256()) },
            AllowedScopes = { "orders.read", "products.read", "reviews.read" },
            AccessTokenLifetime = 900
        },

        // 3) swagger — ПУБЛІЧНИЙ клієнт (код живе в браузері, секрет там не сховати): Authorization Code + PKCE, без секрету
        new Client
        {
            ClientId = "swagger",
            ClientName = "Swagger UI (public, PKCE)",
            AllowedGrantTypes = GrantTypes.Code,
            RequireClientSecret = false,
            RequirePkce = true,
            RedirectUris = [.. SwaggerOrigins.Select(o => $"{o}/swagger/oauth2-redirect.html")],
            AllowedCorsOrigins = [.. SwaggerOrigins],
            AllowedScopes = [IdentityServerConstants.StandardScopes.OpenId, IdentityServerConstants.StandardScopes.Profile, "roles", .. AllApiScopes],
            RequireConsent = false,
            AccessTokenLifetime = 900
        }
    ];
}
