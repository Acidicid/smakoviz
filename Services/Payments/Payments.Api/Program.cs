using Microsoft.OpenApi.Models;

// =====================================================================
// SmakoViz · Payments (Лаб. 09) — демо-сервіс для перевірки permission-based доступу.
// Через Gateway: http://localhost:5000/api/payments (потрібен токен з дозволами payments:*).
// =====================================================================
var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
// токени Auth Service, IdentityServer і Keycloak; аудиторія — payments-api
builder.AddPlatformAuthentication(audience: "payments-api");

builder.Services.AddControllers();
builder.Services.AddProblemDetails();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo { Title = "SmakoViz Payments (demo)", Version = "v1" });
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT"
    });
    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        [new OpenApiSecurityScheme { Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" } }] = []
    });
});

var app = builder.Build();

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
