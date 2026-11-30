# =====================================================================
# SmakoViz · Auth Service — багатоетапний образ (Лаб. 10). Збирати з КОРЕНЯ репозиторію:
#   docker build -t :v1 -f Services/Auth/Auth.Api/Dockerfile .
# Етап build — SDK (~800 МБ) лише компілює; фінальний образ aspnet (~200 МБ) містить тільки результат publish.
# Аналогія: на кухні (SDK) готують, а клієнту виносять лише тарілку (aspnet), без плити й каструль.
# =====================================================================

# ---------- Етап 1: build (спершу ЛИШЕ .csproj → restore кешується окремим шаром) ----------
FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src
COPY ["Directory.Build.props", "./"]
COPY ["Platform.ServiceDefaults/Platform.ServiceDefaults.csproj", "Platform.ServiceDefaults/"]
COPY ["Services/Auth/Auth.Api/Auth.Api.csproj", "Services/Auth/Auth.Api/"]
RUN dotnet restore "Services/Auth/Auth.Api/Auth.Api.csproj"

# тепер увесь код: зміна .cs не скидає кеш restore — пакети не завантажуються заново
COPY . .
WORKDIR "/src/Services/Auth/Auth.Api"
RUN dotnet build "Auth.Api.csproj" -c Release -o /app/build --no-restore

# ---------- Етап 2: publish ----------
FROM build AS publish
RUN dotnet publish "Auth.Api.csproj" -c Release -o /app/publish --no-restore /p:UseAppHost=false

# ---------- Етап 3: final — лише рантайм ASP.NET Core ----------
FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS final
WORKDIR /app
# образи .NET 8+ слухають порт 8080 (ASPNETCORE_HTTP_PORTS=8080) і мають не-root користувача app
EXPOSE 8080
COPY --from=publish /app/publish .
USER $APP_UID
ENTRYPOINT ["dotnet", "Auth.Api.dll"]
