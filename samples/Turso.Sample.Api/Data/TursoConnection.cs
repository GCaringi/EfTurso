using Microsoft.Extensions.Configuration;

namespace Turso.Sample.Api.Data;

/// <summary>
/// Risolve la connection string Turso da una delle tre fonti (in ordine di precedenza):
///
///   1. Variabili d'ambiente TURSO_URL / TURSO_TOKEN;
///   2. Sezione "Turso" della configurazione — Turso:Url + Turso:Token
///      (appsettings.json, appsettings.local.json, appsettings.Development.json…);
///   3. ConnectionStrings:Turso come stringa completa "Server=...;Token=...".
///
/// Restituisce null se nessuna fonte è configurata.
/// </summary>
public static class TursoConnection
{
    public static string? Resolve(IConfiguration configuration)
    {
        // 1) Env vars (massima precedenza, come in qualsiasi deploy).
        var server = Environment.GetEnvironmentVariable("TURSO_URL");
        var token = Environment.GetEnvironmentVariable("TURSO_TOKEN");

        // 2) Sezione Turso in appsettings(.local|.Development).json.
        server ??= configuration["Turso:Url"];
        token ??= configuration["Turso:Token"];

        if (!string.IsNullOrWhiteSpace(server) && !string.IsNullOrWhiteSpace(token))
        {
            return $"Server={server};Token={token}";
        }

        // 3) Connection string completa.
        var full = configuration.GetConnectionString("Turso");
        return string.IsNullOrWhiteSpace(full) ? null : full;
    }
}
