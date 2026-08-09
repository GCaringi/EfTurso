using Microsoft.EntityFrameworkCore;
using Turso.Sample.Api.Data;
using Turso.Sample.Api.Endpoints;
using Turso.Sample.Api.Services;

// ============================================================
// Turso.Sample.Api — Minimal API demo of the Turso.EntityFrameworkCore provider
// ============================================================
// Shows all four cardinalities (1:1, 1:n, n:1, n:n) with full CRUD for every
// entity, GetById, and basic filters. Queries live in the Services (DbContext
// injected, no repository pattern). Swagger UI at /swagger.
//
// Prerequisites — Turso Cloud credentials, one of these three (in precedence order):
//   1. TURSO_URL / TURSO_TOKEN environment variables;
//   2. "Turso" section (Turso:Url / Turso:Token) or ConnectionStrings:Turso in appsettings.json;
//   3. Same keys in appsettings.local.json (gitignored — recommended for the token).
// ============================================================

var builder = WebApplication.CreateBuilder(args);

// Also load appsettings.local.json (gitignored): put credentials there without
// risking committing them. Precedence: env vars > appsettings.local.json > appsettings.json.
builder.Configuration.AddJsonFile("appsettings.local.json", optional: true, reloadOnChange: true);

var connectionString = TursoConnection.Resolve(builder.Configuration)
    ?? throw new InvalidOperationException(
        "Turso credentials are missing. Set them in appsettings.json (Turso section or " +
        "ConnectionStrings:Turso), in appsettings.local.json, or via the TURSO_URL and " +
        "TURSO_TOKEN environment variables.");

// ---- EF Core + Turso provider ----
builder.Services.AddDbContext<AppDbContext>(options => options.UseTurso(connectionString));

// ---- Service layer: queries live here, the DbContext is injected ----
builder.Services.AddScoped<CustomerService>();
builder.Services.AddScoped<CustomerProfileService>();
builder.Services.AddScoped<OrderService>();
builder.Services.AddScoped<OrderItemService>();
builder.Services.AddScoped<ProductService>();

// ---- Swagger ----
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new Microsoft.OpenApi.Models.OpenApiInfo
    {
        Title = "Turso.Sample.Api",
        Version = "v1",
        Description =
            "Minimal API demo of the Turso.EntityFrameworkCore provider: 1:1, 1:n, n:1, and n:n " +
            "relationships with full CRUD, GetById, and basic filters.",
    });
});

var app = builder.Build();

// ---- Apply migrations and (optionally) seed demo data ----
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.MigrateAsync();

    if (app.Configuration.GetValue("Seed:Enabled", defaultValue: true))
    {
        await SeedData.SeedAsync(db);
    }
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// ---- Minimal API endpoints ----
app.MapCustomerEndpoints();
app.MapCustomerProfileEndpoints();
app.MapOrderEndpoints();
app.MapProductEndpoints();

app.Run();
