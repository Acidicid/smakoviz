// =====================================================================
// SmakoViz · .NET Aspire AppHost — вся платформа однією командою:
//   SQL Server + MongoDB + Redis + RabbitMQ + Keycloak → identityserver, auth-api →
//   delivery-api, menu-api, reviews-api, payments-api → aggregator → api-gateway (http://localhost:5000)
//   dotnet run --project Platform.AppHost
// Порядок запуску задають ланцюжки WaitFor: БД → сервіси → Aggregator → Gateway.
// =====================================================================

var builder = DistributedApplication.CreateBuilder(args);

// SQL Server у контейнері + volume, щоб дані переживали перезапуск.
// Ім'я бази-ресурсу "DeliveryDb" = ім'я рядка підключення в Delivery.Api (ConnectionStrings:DeliveryDb),
// тому Aspire сам передасть його в API через змінну ConnectionStrings__DeliveryDb — код API не змінюється.
// Пароль SQL Server — СЕКРЕТНИЙ параметр (Лаб. 05): не в коді, а в user secrets AppHost
// ("Parameters:sql-password") або вводиться в Dashboard. У Dashboard значення приховане.
var sqlPassword = builder.AddParameter("sql-password", secret: true);

var sql = builder.AddSqlServer("sql", password: sqlPassword)
    .WithDataVolume("smakoviz-delivery-sql")
    .WithLifetime(ContainerLifetime.Persistent);   // контейнер не перестворюється при кожному запуску

// ---------- Лаб. 06: Redis — розподілений кеш (L2) для сервісів і Aggregator ----------
// Рядок підключення потрапляє в сервіси як ConnectionStrings:redis (адреса в appsettings не потрібна).
// Volume — кеш переживає перезапуск контейнера.
var redis = builder.AddRedis("redis")
    .WithDataVolume("smakoviz-redis")
    .WithLifetime(ContainerLifetime.Persistent);

// ---------- Лаб. 08: RabbitMQ — асинхронні інтеграційні події між сервісами ----------
// Volume — durable-черги й persistent-повідомлення переживають перезапуск контейнера;
// Management UI (http://localhost:15672 або посилання в Dashboard) — exchange-і, черги, DLQ, ручна перевірка.
var messaging = builder.AddRabbitMQ("messaging")
    .WithDataVolume("smakoviz-rabbitmq")
    .WithManagementPlugin()
    .WithLifetime(ContainerLifetime.Persistent);

// Кожен мікросервіс — СВОЯ база (Лаб. 01), хоч і на одному сервері SQL у розробці.
var deliveryDb = sql.AddDatabase("DeliveryDb", databaseName: "SmakoViz_Delivery");   // Проєкт №1 — ADO.NET + Dapper
var menuDb = sql.AddDatabase("MenuDb", databaseName: "SmakoViz_Menu");               // Проєкт №2 — EF Core

// ---------- Лаб. 09: окремі бази для Auth Service (ASP.NET Identity) і Duende IdentityServer ----------
var identityDb = sql.AddDatabase("IdentityDb", databaseName: "SmakoViz_Identity");
var identityServerDb = sql.AddDatabase("IdentityServerDb", databaseName: "SmakoViz_IdentityServer");

// Секрети Лаб. 09 — параметри AppHost (значення для розробки: appsettings.Development.json, у Dashboard приховані)
var jwtSigningKey = builder.AddParameter("jwt-signing-key", secret: true);                // підпис токенів Auth Service (HS256)
var aggregatorSecret = builder.AddParameter("aggregator-client-secret", secret: true);    // клієнт "aggregator" в IdentityServer
var keycloakAdminPassword = builder.AddParameter("keycloak-admin-password", secret: true);

// ---------- Лаб. 09, Ч.3: Keycloak (траєкторія А — Aspire.Hosting.Keycloak + volume) ----------
// Фіксований порт 8080: на нього дивиться Pulumi (infra/keycloak), який створює realm "smakoviz",
// resource servers, ролі, клієнтів і тестових користувачів. Volume — realm переживає перезапуск.
var keycloak = builder.AddKeycloak("keycloak", port: 8080, adminPassword: keycloakAdminPassword)
    .WithDataVolume("smakoviz-keycloak")
    .WithLifetime(ContainerLifetime.Persistent);

// ---------- Лаб. 09, Ч.2: Duende IdentityServer (https://localhost:5001) ----------
var identityServer = builder.AddProject<Projects.Platform_IdentityServer>("identityserver", launchProfileName: "https")
    .WithReference(identityServerDb)
    .WaitFor(identityServerDb)
    .WithEnvironment("IdentityServer__AggregatorSecret", aggregatorSecret)
    .WithHttpHealthCheck("/health", endpointName: "http")
    .WithExternalHttpEndpoints();
var identityServerAuthority = identityServer.GetEndpoint("https");   // Authority для JwtBearer у сервісах

// ---------- Лаб. 09, Ч.1: Auth Service (ASP.NET Identity + JWT) ----------
var authApi = builder.AddProject<Projects.Auth_Api>("auth-api")
    .WithReference(identityDb)
    .WaitFor(identityDb)
    .WithEnvironment("Jwt__SigningKey", jwtSigningKey)
    .WithHttpHealthCheck("/health/ready", endpointName: "http")
    .WithExternalHttpEndpoints();

// Варіант 1 (без контейнера Aspire): використати вже запущену базу з Лаб. 01 (db/deploy.ps1):
//   var deliveryDb = builder.AddConnectionString("DeliveryDb");
// і прописати рядок у appsettings.json цього проєкту: "ConnectionStrings": { "DeliveryDb": "..." }

// launchProfileName "https": HTTPS-endpoint з HTTP/1.1 + HTTP/2 (ALPN) — потрібен для gRPC (Лаб. 06);
// REST через Gateway іде на http-endpoint того самого сервісу.
var delivery = builder.AddProject<Projects.Delivery_Api>("delivery-api", launchProfileName: "https")
    .WithReference(deliveryDb)
    .WaitFor(deliveryDb)
    .WithReference(redis)
    .WaitFor(redis)
    .WithReference(messaging)   // Лаб. 08: публікує OrderPlaced, споживає menu.dish.*
    .WaitFor(messaging)
    // Лаб. 09: перевірка JWT трьох постачальників — ключ Auth Service, Authority IdentityServer, realm Keycloak
    .WithEnvironment("Jwt__SigningKey", jwtSigningKey)
    .WithEnvironment("Authentication__IdentityServer__Authority", identityServerAuthority)
    .WithReference(keycloak)    // Лаб. 09: AddKeycloakJwtBearer("keycloak", realm "smakoviz"), audience orders-api
    .WithEnvironment("Database__Initialize", "true")  // застосувати schema/procedures/seed з Лаб. 01
    // Лаб. 07: Dashboard показує Healthy/Degraded/Unhealthy, а WaitFor(delivery) чекає ЗДОРОВИЙ сервіс, а не лише запущений
    .WithHttpHealthCheck("/health/ready", endpointName: "http")
    .WithExternalHttpEndpoints();

// Сервіс «Меню» (Лаб. 03): ім'я ресурсу "MenuDb" = ConnectionStrings:MenuDb у Menu.Api;
// схему створюють міграції EF Core (MigrateAsync при старті), дані — HasData + DbInitializer.
var menu = builder.AddProject<Projects.Menu_Api>("menu-api", launchProfileName: "https")
    .WithReference(menuDb)
    .WaitFor(menuDb)
    .WithReference(redis)
    .WaitFor(redis)
    .WithReference(messaging)   // Лаб. 08: публікує menu.dish.*, споживає OrderPlaced
    .WaitFor(messaging)
    // Лаб. 09: перевірка JWT трьох постачальників — ключ Auth Service, Authority IdentityServer, realm Keycloak
    .WithEnvironment("Jwt__SigningKey", jwtSigningKey)
    .WithEnvironment("Authentication__IdentityServer__Authority", identityServerAuthority)
    .WithReference(keycloak)    // Лаб. 09: audience products-api
    .WithHttpHealthCheck("/health/ready", endpointName: "http")
    .WithExternalHttpEndpoints();

// Сервіс «Відгуки» (Лаб. 04, Clean Architecture + CQRS): MongoDB у контейнері.
// Ім'я ресурсу "ReviewsDb" → ConnectionStrings__ReviewsDb, який Reviews.Infrastructure ставить
// поверх секції MongoDb з appsettings. Індекси й seed-дані сервіс створює сам при старті.
var mongo = builder.AddMongoDB("mongo")
    .WithDataVolume("smakoviz-reviews-mongo")
    .WithLifetime(ContainerLifetime.Persistent);

var reviewsDb = mongo.AddDatabase("ReviewsDb", databaseName: "smakoviz_feedback");

var reviews = builder.AddProject<Projects.Reviews_WebApi>("reviews-api", launchProfileName: "https")
    .WithReference(reviewsDb)
    .WaitFor(reviewsDb)
    .WithReference(redis)
    .WaitFor(redis)
    .WithReference(messaging)   // Лаб. 08: споживає menu.dish.updated
    .WaitFor(messaging)
    // Лаб. 09: перевірка JWT трьох постачальників — ключ Auth Service, Authority IdentityServer, realm Keycloak
    .WithEnvironment("Jwt__SigningKey", jwtSigningKey)
    .WithEnvironment("Authentication__IdentityServer__Authority", identityServerAuthority)
    .WithHttpHealthCheck("/health/ready", endpointName: "http")
    .WithExternalHttpEndpoints();

// ---------- Лаб. 09: демо-сервіс «Платежі» — permission-based доступ (payments:* лише в admin) ----------
var payments = builder.AddProject<Projects.Payments_Api>("payments-api")
    // Лаб. 09: перевірка JWT трьох постачальників — ключ Auth Service, Authority IdentityServer, realm Keycloak
    .WithEnvironment("Jwt__SigningKey", jwtSigningKey)
    .WithEnvironment("Authentication__IdentityServer__Authority", identityServerAuthority)
    .WithReference(keycloak)    // audience payments-api
    .WithHttpHealthCheck("/health/ready", endpointName: "http")
    .WithExternalHttpEndpoints();

// ---------- Лаб. 05: Aggregator + API Gateway ----------
// WithReference(сервіс) → service discovery: у коді Aggregator/Gateway адреса — це ім'я ресурсу
// ("https+http://menu-api", "http://menu-api"), а реальний порт підставляє Aspire.
var aggregator = builder.AddProject<Projects.Platform_Aggregator>("aggregator")
    .WithReference(delivery).WithReference(menu).WithReference(reviews)
    .WaitFor(delivery).WaitFor(menu).WaitFor(reviews)
    .WithReference(redis).WaitFor(redis)    // Лаб. 06: кеш агрегованих відповідей
    // Лаб. 09: перевірка JWT трьох постачальників — ключ Auth Service, Authority IdentityServer, realm Keycloak
    .WithEnvironment("Jwt__SigningKey", jwtSigningKey)
    .WithEnvironment("Authentication__IdentityServer__Authority", identityServerAuthority)
    // Лаб. 09, Ч.2: сервісний токен Client Credentials (клієнт "aggregator") для gRPC/HTTP-викликів
    .WithEnvironment("Authentication__IdentityServer__ClientSecret", aggregatorSecret)
    .WaitFor(identityServer)
    .WithHttpHealthCheck("/health/ready", endpointName: "http");   // Лаб. 07: readiness = gRPC-залежності + Redis

// Gateway — єдина точка входу з ФІКСОВАНИМ портом 5000; стартує останнім.
builder.AddProject<Projects.Platform_ApiGateway>("api-gateway")
    .WithHttpEndpoint(port: 5000, name: "public")
    .WithReference(delivery).WithReference(menu).WithReference(reviews)
    .WithReference(aggregator)
    .WithReference(authApi).WithReference(payments)   // Лаб. 09: /api/auth, /api/users, /api/payments
    .WithReference(keycloak)
    // Лаб. 09: перевірка JWT трьох постачальників — ключ Auth Service, Authority IdentityServer, realm Keycloak
    .WithEnvironment("Jwt__SigningKey", jwtSigningKey)
    .WithEnvironment("Authentication__IdentityServer__Authority", identityServerAuthority)
    .WaitFor(aggregator)
    .WaitFor(authApi)
    .WithHttpHealthCheck("/health/live", endpointName: "http")
    .WithExternalHttpEndpoints();

builder.Build().Run();
