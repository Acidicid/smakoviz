using Auth.Api.Data;
using Auth.Api.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi.Models;

// =====================================================================
// SmakoViz · Auth Service (Лаб. 09, Ч.1) — ASP.NET Identity + JWT.
// Через Gateway: http://localhost:5000/api/auth/... та /api/users/...
// =====================================================================
var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
// перевіряє ВЛАСНІ токени (AuthService) — для [Authorize] на logout / change-password / users
builder.AddPlatformAuthentication(audience: null);

// ---------- Окрема база IdentityDb (Aspire: ConnectionStrings:IdentityDb) ----------
var connectionString = builder.Configuration.GetConnectionString("IdentityDb")
    ?? throw new InvalidOperationException("Connection string 'IdentityDb' is not configured");
builder.Services.AddDbContext<AuthDbContext>(options => options.UseSqlServer(connectionString,
    sql => sql.EnableRetryOnFailure(maxRetryCount: 5)));

// ---------- ASP.NET Identity: вимоги до пароля, lockout, підтвердження email ----------
builder.Services.AddIdentity<ApplicationUser, IdentityRole>(options =>
    {
        options.Password.RequiredLength = 8;
        options.Password.RequireDigit = true;
        options.Password.RequireLowercase = true;
        options.Password.RequireUppercase = true;
        options.Password.RequireNonAlphanumeric = true;
        options.Password.RequiredUniqueChars = 4;

        options.Lockout.AllowedForNewUsers = true;
        options.Lockout.MaxFailedAccessAttempts = 5;                      // 5 невдалих спроб →
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15); // → блокування на 15 хв

        options.User.RequireUniqueEmail = true;
        options.SignIn.RequireConfirmedEmail = true;   // без підтвердження email вхід заблоковано
    })
    .AddEntityFrameworkStores<AuthDbContext>()
    .AddDefaultTokenProviders();   // токени підтвердження email і скидання пароля

// одноразові токени email / reset дійсні 24 год
builder.Services.Configure<DataProtectionTokenProviderOptions>(o => o.TokenLifespan = TimeSpan.FromHours(24));

// AddIdentity робить cookie-схему схемою за замовчуванням — повертаємо JWT ("Platform") для API
builder.Services.PostConfigure<Microsoft.AspNetCore.Authentication.AuthenticationOptions>(options =>
{
    options.DefaultScheme = PlatformAuth.PlatformScheme;
    options.DefaultAuthenticateScheme = PlatformAuth.PlatformScheme;
    options.DefaultChallengeScheme = PlatformAuth.PlatformScheme;
    options.DefaultForbidScheme = PlatformAuth.PlatformScheme;
});

// ---------- JWT: access 15 хв, refresh 7 днів ----------
builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection("Jwt"));
builder.Services.PostConfigure<JwtOptions>(options =>
{
    if (string.IsNullOrWhiteSpace(options.SigningKey) || options.SigningKey.Length < 32)
        options.SigningKey = "dev-only-signing-key-change-me-in-production-0123456789";   // той самий fallback, що в ServiceDefaults
});
builder.Services.AddScoped<TokenService>();
builder.Services.AddSingleton<IAccountEmailSender, LoggingEmailSender>();

builder.Services.AddControllers();
builder.Services.AddProblemDetails();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo { Title = "SmakoViz Auth Service", Version = "v1" });
    var xml = Path.Combine(AppContext.BaseDirectory, "Auth.Api.xml");
    if (File.Exists(xml)) options.IncludeXmlComments(xml);
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT",
        Description = "Access token з POST /api/auth/login"
    });
    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        [new OpenApiSecurityScheme { Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" } }] = []
    });
});

var app = builder.Build();

// ---------- Міграції Identity + ролі User/Admin (+ тестові користувачі в Development) ----------
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
    await DatabaseMigrator.MigrateOrCreateAsync(db, app.Logger);   // Migrations/ — create-migrations.ps1
    // тестові користувачі: у Development — завжди; деінде (Kubernetes, Лаб. 10) — якщо Seed__Enabled=true
    await IdentitySeeder.SeedAsync(scope.ServiceProvider, app.Configuration,
        app.Configuration.GetValue("Seed:Enabled", app.Environment.IsDevelopment()), app.Logger);
}

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapDefaultEndpoints();
app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();

app.Run();
