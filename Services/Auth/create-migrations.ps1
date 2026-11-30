# Лаб. 09: міграція ASP.NET Identity для Auth Service (контекст AuthDbContext).
# Запуск з КОРЕНЯ репозиторію:  ./Services/Auth/create-migrations.ps1
$ErrorActionPreference = "Stop"
dotnet tool update --global dotnet-ef --version "9.0.*"
dotnet ef migrations add InitialIdentity `
    --project Services/Auth/Auth.Api `
    --startup-project Services/Auth/Auth.Api `
    --context AuthDbContext `
    --output-dir Migrations
dotnet ef migrations script --idempotent `
    --project Services/Auth/Auth.Api `
    --context AuthDbContext `
    --output Services/Auth/Auth.Api/Migrations/InitialIdentity.sql
Write-Host "Done: Services/Auth/Auth.Api/Migrations" -ForegroundColor Green
