# Лаб. 09: міграції ТРЬОХ контекстів Duende IdentityServer.
# Запуск з КОРЕНЯ репозиторію:  ./Platform.IdentityServer/create-migrations.ps1
# (Docker / SQL Server не потрібні — EF лише генерує код міграцій.)
$ErrorActionPreference = "Stop"
dotnet tool update --global dotnet-ef --version "9.0.*"
$p = "Platform.IdentityServer"

dotnet ef migrations add InitialIdentity        -c ApplicationDbContext     -o Migrations/ApplicationDb     --project $p --startup-project $p
dotnet ef migrations add InitialConfiguration   -c ConfigurationDbContext   -o Migrations/ConfigurationDb   --project $p --startup-project $p
dotnet ef migrations add InitialPersistedGrants -c PersistedGrantDbContext  -o Migrations/PersistedGrantDb  --project $p --startup-project $p

Write-Host "Done: $p/Migrations/{ApplicationDb,ConfigurationDb,PersistedGrantDb}" -ForegroundColor Green
