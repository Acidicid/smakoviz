# Міграції Duende IdentityServer — три контексти

| Контекст | Що зберігає | Папка |
|---|---|---|
| `ApplicationDbContext` | користувачі й ролі ASP.NET Identity | `Migrations/ApplicationDb` |
| `ConfigurationDbContext` | clients, API resources, API scopes, identity resources | `Migrations/ConfigurationDb` |
| `PersistedGrantDbContext` | коди авторизації, refresh-токени, згоди, ключі підпису | `Migrations/PersistedGrantDb` |

Створити (один раз, з кореня репозиторію): `./Platform.IdentityServer/create-migrations.ps1`.
Застосовуються при старті в `SeedData.InitializeAsync`.
