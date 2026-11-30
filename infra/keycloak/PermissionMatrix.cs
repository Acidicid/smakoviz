namespace SmakoViz.Keycloak;

/// <summary>
/// Матриця доступу — ЄДИНЕ джерело правди про те, хто що може. З неї Pulumi будує і клієнтські ролі
/// ("orders:read"…), і composite realm-ролі, і permission policies Authorization Services.
///
///                 orders                     products                   payments
///   admin    read create update delete   read create update delete   read create update delete
///   manager  read create update delete   read create update          —
///   user     read create                 read                        —
///   guest    —                           read                        —
///
/// payments — лише admin (фінансові операції). Сервіси перевіряють це атрибутом [RequirePermission("payments:create")].
/// </summary>
public static class PermissionMatrix
{
    public static readonly string[] Scopes = ["read", "create", "update", "delete"];

    /// <summary>Resource server (клієнт Keycloak = аудиторія токена) → ресурс → URI сервісу.</summary>
    public static readonly ResourceServer[] ResourceServers =
    [
        new("orders-api", "orders", "SmakoViz Delivery — замовлення", "/api/delivery/*"),
        new("products-api", "products", "SmakoViz Menu — страви й ресторани", "/api/menu/*"),
        new("payments-api", "payments", "SmakoViz Payments — платежі", "/api/payments/*")
    ];

    public static readonly string[] Roles = ["admin", "manager", "user", "guest"];

    /// <summary>Роль → ресурс → дозволені scopes.</summary>
    public static readonly Dictionary<string, Dictionary<string, string[]>> Grants = new()
    {
        ["admin"] = new()
        {
            ["orders"] = Scopes,
            ["products"] = Scopes,
            ["payments"] = Scopes
        },
        ["manager"] = new()
        {
            ["orders"] = Scopes,
            ["products"] = ["read", "create", "update"]
        },
        ["user"] = new()
        {
            ["orders"] = ["read", "create"],
            ["products"] = ["read"]
        },
        ["guest"] = new()
        {
            ["products"] = ["read"]
        }
    };

    public static string[] ScopesFor(string role, string resource)
        => Grants.TryGetValue(role, out var resources) && resources.TryGetValue(resource, out var scopes) ? scopes : [];

    /// <summary>Ролі, яким дозволено resource:scope (для permission policy).</summary>
    public static IEnumerable<string> RolesAllowed(string resource, string scope)
        => Roles.Where(role => ScopesFor(role, resource).Contains(scope));
}

public sealed record ResourceServer(string ClientId, string Resource, string DisplayName, string Uri);
