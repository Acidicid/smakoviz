using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Platform.IdentityServer;
using Platform.IdentityServer.Data;

// =====================================================================
// SmakoViz · Duende IdentityServer (Лаб. 09, Ч.2) — https://localhost:5001
//   discovery:  https://localhost:5001/.well-known/openid-configuration
//   token:      https://localhost:5001/connect/token
// =====================================================================
var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

// ---------- Окрема база IdentityServerDb (Aspire: ConnectionStrings:IdentityServerDb) ----------
var connectionString = builder.Configuration.GetConnectionString("IdentityServerDb")
    ?? throw new InvalidOperationException("Connection string 'IdentityServerDb' is not configured");
var migrationsAssembly = typeof(Program).Assembly.GetName().Name;   // міграції трьох контекстів — у цьому проєкті

builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseSqlServer(connectionString, sql => sql.MigrationsAssembly(migrationsAssembly)));

// ---------- ASP.NET Identity — сховище користувачів ----------
builder.Services.AddIdentity<ApplicationUser, IdentityRole>(options =>
    {
        options.Password.RequiredLength = 8;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        // короткі імена claims, як у JWT: sub, name, role
        options.ClaimsIdentity.UserIdClaimType = "sub";
        options.ClaimsIdentity.UserNameClaimType = "name";
        options.ClaimsIdentity.RoleClaimType = "role";
    })
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddDefaultTokenProviders();

// ---------- IdentityServer: ASP.NET Identity + EF-сховища конфігурації й операційних даних ----------
builder.Services.AddIdentityServer(options =>
    {
        options.Events.RaiseErrorEvents = true;
        options.Events.RaiseInformationEvents = true;
        options.Events.RaiseFailureEvents = true;
        options.Events.RaiseSuccessEvents = true;
        options.EmitStaticAudienceClaim = false;   // aud = ApiResource (orders-api, …), а не issuer/resources
    })
    .AddConfigurationStore(options =>   // clients, scopes, resources → БД
        options.ConfigureDbContext = db => db.UseSqlServer(connectionString, sql => sql.MigrationsAssembly(migrationsAssembly)))
    .AddOperationalStore(options =>     // коди авторизації, refresh-токени, ключі підпису → БД
    {
        options.ConfigureDbContext = db => db.UseSqlServer(connectionString, sql => sql.MigrationsAssembly(migrationsAssembly));
        options.EnableTokenCleanup = true;       // фонове прибирання прострочених грантів
        options.TokenCleanupInterval = 3600;
    })
    .AddAspNetIdentity<ApplicationUser>();       // логін через UserManager/SignInManager, claims з Identity

builder.Services.AddRazorPages();   // Quickstart UI: Pages/Account/Login, Pages/Account/Logout

var app = builder.Build();

await SeedData.InitializeAsync(app);   // міграції 3 контекстів + clients/scopes/resources + тестові користувачі

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseStaticFiles();
app.UseRouting();
app.UseIdentityServer();   // містить UseAuthentication
app.UseAuthorization();

app.MapRazorPages();
app.MapDefaultEndpoints();

app.Run();
