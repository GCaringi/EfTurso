using Microsoft.EntityFrameworkCore;
using Turso.Sample.Api.Data;
using Turso.Sample.Api.Endpoints;
using Turso.Sample.Api.Services;

// ============================================================
// Turso.Sample.Api — Minimal API demo del provider Turso.EntityFrameworkCore
// ============================================================
// Mostra le quattro cardinalità (1:1, 1:n, n:1, n:n) con CRUD completo per ogni
// entità, GetById e filtri di base. Le query vivono nei Service (DbContext iniettato,
// nessun repository pattern). Swagger UI su /swagger.
//
// Prerequisiti — credenziali Turso Cloud, una di queste tre (in ordine di precedenza):
//   1. Variabili d'ambiente TURSO_URL / TURSO_TOKEN;
//   2. Sezione "Turso" (Turso:Url / Turso:Token) o ConnectionStrings:Turso in appsettings.json;
//   3. Stesse chiavi in appsettings.local.json (gitignorato — consigliato per il token).
// ============================================================

var builder = WebApplication.CreateBuilder(args);

// Carica anche appsettings.local.json (gitignorato): qui puoi mettere le credenziali
// senza rischiare di committarle. Precedenza: env vars > appsettings.local.json > appsettings.json.
builder.Configuration.AddJsonFile("appsettings.local.json", optional: true, reloadOnChange: true);

var connectionString = TursoConnection.Resolve(builder.Configuration)
    ?? throw new InvalidOperationException(
        "Mancano le credenziali Turso. Impostale in appsettings.json (sezione Turso oppure " +
        "ConnectionStrings:Turso), in appsettings.local.json, oppure con le variabili " +
        "d'ambiente TURSO_URL e TURSO_TOKEN.");

// ---- EF Core + provider Turso ----
builder.Services.AddDbContext<AppDbContext>(options => options.UseTurso(connectionString));

// ---- Service layer: le query stanno qui, il DbContext è iniettato ----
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
            "Minimal API demo del provider Turso.EntityFrameworkCore: relazioni 1:1, 1:n, n:1 e n:n " +
            "con CRUD completo, GetById e filtri di base.",
    });
});

var app = builder.Build();

// ---- Applica le migration e (opzionale) inserisce i dati demo ----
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
