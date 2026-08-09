using Microsoft.Extensions.Configuration;

namespace Turso.Sample.Api.Data;

/// <summary>
/// Resolves the Turso connection string from one of three sources (in precedence order):
///
///   1. TURSO_URL / TURSO_TOKEN environment variables;
///   2. "Turso" configuration section — Turso:Url + Turso:Token
///      (appsettings.json, appsettings.local.json, appsettings.Development.json…);
///   3. ConnectionStrings:Turso as a full "Server=...;Token=..." string.
///
/// Returns null if none of the sources is configured.
/// </summary>
public static class TursoConnection
{
    public static string? Resolve(IConfiguration configuration)
    {
        // 1) Env vars (highest precedence, as in any deployment).
        var server = Environment.GetEnvironmentVariable("TURSO_URL");
        var token = Environment.GetEnvironmentVariable("TURSO_TOKEN");

        // 2) Turso section in appsettings(.local|.Development).json.
        server ??= configuration["Turso:Url"];
        token ??= configuration["Turso:Token"];

        if (!string.IsNullOrWhiteSpace(server) && !string.IsNullOrWhiteSpace(token))
        {
            return $"Server={server};Token={token}";
        }

        // 3) Full connection string.
        var full = configuration.GetConnectionString("Turso");
        return string.IsNullOrWhiteSpace(full) ? null : full;
    }
}
