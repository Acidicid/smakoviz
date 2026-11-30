# infra/keycloak — Keycloak як код (Pulumi, C#)

Що створює `pulumi up` (стек `dev`, Keycloak з AppHost на `http://localhost:8080`):

| Ресурс | Файл |
|---|---|
| realm `smakoviz` (токени 15 хв) | `Program.cs` |
| resource servers `orders-api`, `products-api`, `payments-api`: Authorization Services, scopes `read/create/update/delete`, ресурс з URI, клієнтські ролі `orders:read` … | `KeycloakFactory.CreateResourceServer` |
| realm-ролі `admin`, `manager`, `user`, `guest` — composite з клієнтських ролей за матрицею | `PermissionMatrix.cs`, `Program.cs` |
| role policies + scope permissions (payments — лише admin) | `CreateRolePolicy`, `CreateScopePermission` |
| клієнт `smakoviz-web` (Authorization Code + PKCE) і `smakoviz-service` (Client Credentials) | `CreateAuthorizationCodeClient`, `CreateClientCredentialsClient` |
| mappers: `aud` для кожного resource server, `authorization.permissions`, `roles` | `AddPermissionMappers` |
| користувачі `kc.admin`, `kc.manager`, `kc.user`, `kc.guest` (пароль `Test#2026`) | `CreateTestUser` |
| outputs: issuer, token endpoint, client ids, секрет сервісного клієнта | `Program.cs` |

## Запуск

```powershell
# 1. Платформа з Keycloak має працювати: dotnet run --project Platform.AppHost
# 2. Pulumi CLI: winget install pulumi   (або https://www.pulumi.com/docs/install/)
cd infra/keycloak
pulumi login --local                 # стан у файлі на диску, без облікового запису Pulumi Cloud
$env:PULUMI_CONFIG_PASSPHRASE = ""   # порожня фраза для локального стеку (лише навчальний стенд)
pulumi stack init dev
pulumi config set --secret keycloak:password SmakoViz_Keycloak_2026   # = Parameters:keycloak-admin-password з AppHost
pulumi preview                       # що буде створено
pulumi up --yes
pulumi stack output                  # issuer, clients, test users
pulumi stack output clientCredentialsSecret --show-secrets
```

## Перевірка токена

```powershell
$token = (Invoke-RestMethod -Method Post http://localhost:8080/realms/smakoviz/protocol/openid-connect/token `
  -Body @{ grant_type="password"; client_id="smakoviz-web"; username="kc.user"; password="Test#2026" }).access_token
# jwt.io → claim authorization.permissions: ["orders:read","orders:create","products:read"]
curl.exe -H "Authorization: Bearer $token" http://localhost:5000/api/menu/dishes/101     # 200
curl.exe -H "Authorization: Bearer $token" http://localhost:5000/api/payments            # 403 — payments лише admin
```
