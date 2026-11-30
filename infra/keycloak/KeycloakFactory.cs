using Pulumi;
using Pulumi.Keycloak;
using Pulumi.Keycloak.Inputs;
using OpenId = Pulumi.Keycloak.OpenId;
using OpenIdInputs = Pulumi.Keycloak.OpenId.Inputs;

namespace SmakoViz.Keycloak;

/// <summary>
/// Фабричні / extension-методи: однотипні ресурси Keycloak створюються однаково і в одному місці,
/// а Program.cs читається як опис («що»), а не як набір налаштувань («як»).
/// </summary>
public static class KeycloakFactory
{
    /// <summary>
    /// Resource server (bearer-only сервіс з Authorization Services): клієнт + scopes read|create|update|delete +
    /// ресурс + клієнтські ролі "resource:scope" (саме вони потрапляють у токен як authorization.permissions).
    /// </summary>
    public static ResourceServerResources CreateResourceServer(this Realm realm, ResourceServer server)
    {
        var client = new OpenId.Client(server.ClientId, new OpenId.ClientArgs
        {
            RealmId = realm.Id,
            ClientId = server.ClientId,
            Name = server.DisplayName,
            Enabled = true,
            AccessType = "CONFIDENTIAL",        // resource server: сам токени не запитує, лише приймає
            StandardFlowEnabled = false,
            DirectAccessGrantsEnabled = false,
            ServiceAccountsEnabled = true,       // обов'язково для Authorization Services
            Authorization = new OpenIdInputs.ClientAuthorizationArgs
            {
                PolicyEnforcementMode = "ENFORCING",
                DecisionStrategy = "AFFIRMATIVE",  // достатньо, щоб дозволила хоч одна permission
                AllowRemoteResourceManagement = false
            }
        });

        var scopes = PermissionMatrix.Scopes.ToDictionary(scope => scope, scope =>
            new OpenId.ClientAuthorizationScope($"{server.ClientId}-scope-{scope}", new OpenId.ClientAuthorizationScopeArgs
            {
                RealmId = realm.Id,
                ResourceServerId = client.ResourceServerId,
                Name = scope
            }));

        var resource = new OpenId.ClientAuthorizationResource($"{server.ClientId}-resource", new OpenId.ClientAuthorizationResourceArgs
        {
            RealmId = realm.Id,
            ResourceServerId = client.ResourceServerId,
            Name = server.Resource,
            DisplayName = server.DisplayName,
            Uris = { server.Uri },
            Scopes = PermissionMatrix.Scopes
        }, new CustomResourceOptions { DependsOn = scopes.Values.Cast<Resource>().ToList() });

        var permissionRoles = PermissionMatrix.Scopes.ToDictionary(scope => scope, scope =>
            new Role($"{server.ClientId}-role-{scope}", new RoleArgs
            {
                RealmId = realm.Id,
                ClientId = client.Id,
                Name = $"{server.Resource}:{scope}",   // orders:read — такий самий рядок, як у [RequirePermission]
                Description = $"Permission {scope} on {server.Resource}"
            }));

        return new ResourceServerResources(server, client, resource, scopes, permissionRoles);
    }

    /// <summary>Policy «має realm-роль X» у resource server (для permissions за матрицею).</summary>
    public static OpenId.ClientRolePolicy CreateRolePolicy(this ResourceServerResources server, Realm realm, string roleName, Role realmRole)
        => new($"{server.Server.ClientId}-policy-{roleName}", new OpenId.ClientRolePolicyArgs
        {
            RealmId = realm.Id,
            ResourceServerId = server.Client.ResourceServerId,
            Name = $"role-{roleName}",
            Type = "role",
            Logic = "POSITIVE",
            DecisionStrategy = "UNANIMOUS",
            Roles = { new OpenIdInputs.ClientRolePolicyRoleArgs { Id = realmRole.Id, Required = true } }
        });

    /// <summary>Scope-permission: «scope X ресурсу дозволено ролям …» (decision AFFIRMATIVE — достатньо однієї ролі).</summary>
    public static OpenId.ClientAuthorizationPermission CreateScopePermission(this ResourceServerResources server, Realm realm,
        string scope, IEnumerable<OpenId.ClientRolePolicy> policies)
        => new($"{server.Server.ClientId}-permission-{scope}", new OpenId.ClientAuthorizationPermissionArgs
        {
            RealmId = realm.Id,
            ResourceServerId = server.Client.ResourceServerId,
            Name = $"{server.Server.Resource}:{scope}",
            Type = "scope",
            Resources = { server.Resource.Id },
            Scopes = { server.Scopes[scope].Id },
            Policies = ToInputList(policies.Select(p => p.Id)),
            DecisionStrategy = "AFFIRMATIVE"
        });

    /// <summary>
    /// Клієнт Authorization Code (+ PKCE) для людей: Postman, Swagger, фронтенд. Direct access grants увімкнено
    /// лише для навчального стенду (швидко отримати токен curl-ом з логіном і паролем).
    /// </summary>
    public static OpenId.Client CreateAuthorizationCodeClient(this Realm realm, string clientId, string name, params string[] redirectUris)
        => new(clientId, new OpenId.ClientArgs
        {
            RealmId = realm.Id,
            ClientId = clientId,
            Name = name,
            Enabled = true,
            AccessType = "PUBLIC",               // браузер/Postman: секрет не зберегти — захист через PKCE
            StandardFlowEnabled = true,          // Authorization Code
            PkceCodeChallengeMethod = "S256",
            DirectAccessGrantsEnabled = true,    // лише dev: grant_type=password для curl
            ImplicitFlowEnabled = false,
            ServiceAccountsEnabled = false,
            ValidRedirectUris = redirectUris,
            WebOrigins = { "+" }
        });

    /// <summary>Клієнт Client Credentials (сервіс-до-сервісу): service account з realm-роллю.</summary>
    public static OpenId.Client CreateClientCredentialsClient(this Realm realm, string clientId, string name, Role serviceRole)
    {
        var client = new OpenId.Client(clientId, new OpenId.ClientArgs
        {
            RealmId = realm.Id,
            ClientId = clientId,
            Name = name,
            Enabled = true,
            AccessType = "CONFIDENTIAL",
            StandardFlowEnabled = false,
            DirectAccessGrantsEnabled = false,
            ServiceAccountsEnabled = true        // grant_type=client_credentials
        });

        _ = new OpenId.ClientServiceAccountRealmRole($"{clientId}-service-role", new OpenId.ClientServiceAccountRealmRoleArgs
        {
            RealmId = realm.Id,
            ServiceAccountUserId = client.ServiceAccountUserId,
            Role = serviceRole.Name
        });

        return client;
    }

    /// <summary>
    /// Mappers клієнта: aud для кожного resource server + authorization.permissions (клієнтські ролі "resource:scope",
    /// у т.ч. отримані через composite realm-ролі) + realm-ролі в claim "roles".
    /// </summary>
    public static void AddPermissionMappers(this OpenId.Client client, Realm realm, string clientId,
        IEnumerable<ResourceServerResources> servers)
    {
        foreach (var server in servers)
        {
            _ = new OpenId.AudienceProtocolMapper($"{clientId}-aud-{server.Server.ClientId}", new OpenId.AudienceProtocolMapperArgs
            {
                RealmId = realm.Id,
                ClientId = client.Id,
                Name = $"audience {server.Server.ClientId}",
                IncludedClientAudience = server.Server.ClientId,
                AddToAccessToken = true,
                AddToIdToken = false
            });

            _ = new OpenId.UserClientRoleProtocolMapper($"{clientId}-permissions-{server.Server.ClientId}", new OpenId.UserClientRoleProtocolMapperArgs
            {
                RealmId = realm.Id,
                ClientId = client.Id,
                Name = $"permissions {server.Server.ClientId}",
                ClaimName = "authorization.permissions",   // у токені: {"authorization":{"permissions":["orders:read",…]}}
                ClientIdForRoleMappings = server.Server.ClientId,
                Multivalued = true,
                AddToAccessToken = true,
                AddToIdToken = false,
                AddToUserinfo = false
            });
        }

        _ = new OpenId.UserRealmRoleProtocolMapper($"{clientId}-realm-roles", new OpenId.UserRealmRoleProtocolMapperArgs
        {
            RealmId = realm.Id,
            ClientId = client.Id,
            Name = "realm roles",
            ClaimName = "roles",
            Multivalued = true,
            AddToAccessToken = true,
            AddToIdToken = true,
            AddToUserinfo = true
        });
    }

    private static InputList<string> ToInputList(IEnumerable<Output<string>> ids)
    {
        var list = new InputList<string>();
        foreach (var id in ids)
            list.Add(id);
        return list;
    }

    /// <summary>Тестовий користувач з підтвердженим email, постійним паролем і однією realm-роллю.</summary>
    public static User CreateTestUser(this Realm realm, string userName, string firstName, Role role, Input<string> password)
    {
        var user = new User($"user-{userName}", new UserArgs
        {
            RealmId = realm.Id,
            Username = userName,
            Email = $"{userName}@smakoviz.local",
            EmailVerified = true,
            FirstName = firstName,
            LastName = "Test",
            Enabled = true,
            InitialPassword = new UserInitialPasswordArgs { Value = password, Temporary = false }
        });

        _ = new UserRoles($"user-{userName}-roles", new UserRolesArgs
        {
            RealmId = realm.Id,
            UserId = user.Id,
            RoleIds = { role.Id },
            Exhaustive = true   // ролі користувача — рівно ті, що в коді (зайві вручну додані будуть прибрані)
        });

        return user;
    }
}

/// <summary>Усе, що створено для одного resource server.</summary>
public sealed record ResourceServerResources(
    ResourceServer Server,
    OpenId.Client Client,
    OpenId.ClientAuthorizationResource Resource,
    Dictionary<string, OpenId.ClientAuthorizationScope> Scopes,
    Dictionary<string, Role> PermissionRoles);
