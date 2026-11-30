using Pulumi;
using Pulumi.Keycloak;
using SmakoViz.Keycloak;

// =====================================================================
// Лаб. 09, Ч.3 — Keycloak як код (Pulumi, C#). Запуск — README, розділ 16.4:
//   cd infra/keycloak && pulumi login --local && pulumi stack init dev
//   pulumi config set --secret keycloak:password <пароль адміністратора з AppHost>
//   pulumi up
// Аналогія: замість того щоб клацати сотню галочок в адмінці Keycloak (і забути, які саме), ми описуємо
// бажаний стан кодом — Pulumi сам порівняє його з реальним і зробить лише потрібні зміни.
// =====================================================================
return await Deployment.RunAsync(() =>
{
    var config = new Pulumi.Config();
    var testPassword = config.Get("testUserPassword") ?? "Test#2026";

    // ---------- 1. Realm ----------
    var realm = new Realm("smakoviz", new RealmArgs
    {
        RealmName = "smakoviz",
        DisplayName = "SmakoViz",
        Enabled = true,
        SslRequired = "external",           // локально по http, ззовні — лише https
        AccessTokenLifespan = "15m",        // як access-токен Auth Service
        SsoSessionIdleTimeout = "30m",
        SsoSessionMaxLifespan = "10h",
        RegistrationAllowed = false,
        LoginWithEmailAllowed = true
    });

    // ---------- 2. Resource servers зі scopes read | create | update | delete ----------
    var servers = PermissionMatrix.ResourceServers.Select(realm.CreateResourceServer).ToList();

    // ---------- 3. Realm-ролі admin / manager / user / guest — composite з клієнтських ролей за матрицею ----------
    var realmRoles = PermissionMatrix.Roles.ToDictionary(roleName => roleName, roleName =>
        new Role($"role-{roleName}", new RoleArgs
        {
            RealmId = realm.Id,
            Name = roleName,
            Description = $"SmakoViz {roleName}",
            CompositeRoles = ToInputList(servers
                .SelectMany(server => PermissionMatrix.ScopesFor(roleName, server.Server.Resource)
                    .Select(scope => server.PermissionRoles[scope].Id)))
        }));

    // ---------- 4. Permission policies: для кожного resource server — policy на роль і permission на кожен scope ----------
    foreach (var server in servers)
    {
        var policies = PermissionMatrix.Roles.ToDictionary(roleName => roleName,
            roleName => server.CreateRolePolicy(realm, roleName, realmRoles[roleName]));

        foreach (var scope in PermissionMatrix.Scopes)
        {
            var allowed = PermissionMatrix.RolesAllowed(server.Server.Resource, scope).Select(role => policies[role]).ToList();
            if (allowed.Count > 0)   // payments:* → лише policy role-admin
                server.CreateScopePermission(realm, scope, allowed);
        }
    }

    // ---------- 5. Clients: Authorization Code (люди) і Client Credentials (сервіси) ----------
    var webClient = realm.CreateAuthorizationCodeClient("smakoviz-web", "SmakoViz Web / Postman / Swagger",
        "https://oauth.pstmn.io/v1/callback",
        "http://localhost:5000/*",
        "https://localhost:7080/swagger/oauth2-redirect.html",
        "https://localhost:7090/swagger/oauth2-redirect.html",
        "http://localhost:5120/swagger/oauth2-redirect.html");
    webClient.AddPermissionMappers(realm, "smakoviz-web", servers);

    var serviceClient = realm.CreateClientCredentialsClient("smakoviz-service", "SmakoViz internal services", realmRoles["manager"]);
    serviceClient.AddPermissionMappers(realm, "smakoviz-service", servers);

    // ---------- 6. Тестові користувачі — по одному на роль ----------
    var users = new Dictionary<string, User>
    {
        ["admin"] = realm.CreateTestUser("kc.admin", "Адміністратор", realmRoles["admin"], testPassword),
        ["manager"] = realm.CreateTestUser("kc.manager", "Менеджер", realmRoles["manager"], testPassword),
        ["user"] = realm.CreateTestUser("kc.user", "Користувач", realmRoles["user"], testPassword),
        ["guest"] = realm.CreateTestUser("kc.guest", "Гість", realmRoles["guest"], testPassword)
    };

    // ---------- 7. Outputs ----------
    return new Dictionary<string, object?>
    {
        ["realm"] = realm.RealmName,
        ["issuer"] = Output.Format($"http://localhost:8080/realms/{realm.RealmName}"),
        ["tokenEndpoint"] = Output.Format($"http://localhost:8080/realms/{realm.RealmName}/protocol/openid-connect/token"),
        ["resourceServers"] = servers.Select(s => s.Server.ClientId).ToArray(),
        ["roles"] = PermissionMatrix.Roles,
        ["authorizationCodeClientId"] = webClient.ClientId,
        ["clientCredentialsClientId"] = serviceClient.ClientId,
        ["clientCredentialsSecret"] = Output.CreateSecret(serviceClient.ClientSecret),
        ["testUsers"] = users.ToDictionary(u => u.Key, u => (object)u.Value.Username)
    };
});

static InputList<string> ToInputList(IEnumerable<Output<string>> ids)
{
    var list = new InputList<string>();
    foreach (var id in ids)
        list.Add(id);
    return list;
}
