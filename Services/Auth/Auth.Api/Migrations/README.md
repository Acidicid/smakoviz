# Міграції Auth Service (ASP.NET Identity)

Схема: таблиці `AspNetUsers`, `AspNetRoles`, `AspNetUserRoles`, `AspNetUserClaims`, `AspNetUserLogins`,
`AspNetUserTokens`, `AspNetRoleClaims` + `RefreshTokens`.

Створити (один раз, з кореня репозиторію):

```powershell
./Services/Auth/create-migrations.ps1
```

Міграції застосовуються автоматично при старті (`db.Database.MigrateAsync()` у `Program.cs`).
