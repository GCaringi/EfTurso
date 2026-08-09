using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;

namespace Turso.Sample.Api.Data;

/// <summary>
/// Design-time factory for <see cref="AppDbContext"/>, used by `dotnet ef` to build the
/// context without starting the web host:
///
///   dotnet ef migrations add InitialCreate --project samples/Turso.Sample.Api
///   dotnet ef database update             --project samples/Turso.Sample.Api
///
/// Credentials are resolved from the same sources as the app (see <see cref="TursoConnection"/>):
/// TURSO_URL/TURSO_TOKEN env vars, appsettings.json / appsettings.local.json (Turso section or
/// ConnectionStrings:Turso). <c>migrations add</c> never connects to the database, so in the
/// absence of credentials it falls back to harmless placeholders.
/// </summary>
public class AppDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var configuration = new ConfigurationBuilder()
            .SetBasePath(FindProjectDirectory())
            .AddJsonFile("appsettings.json", optional: true)
            .AddJsonFile("appsettings.local.json", optional: true)
            .AddEnvironmentVariables()
            .Build();

        var connectionString = TursoConnection.Resolve(configuration)
            // Placeholder only for `migrations add`; `database update` requires real credentials.
            ?? "Server=https://design-time.invalid;Token=design-time-token";

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseTurso(connectionString)
            .Options;

        return new AppDbContext(options);
    }

    /// <summary>
    /// `dotnet ef` can be launched from any directory (e.g. the repo root): this walks up
    /// from the output directory (bin/...) until it finds the project directory, so
    /// appsettings.json is still read correctly with `--project samples/Turso.Sample.Api`.
    /// </summary>
    private static string FindProjectDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Turso.Sample.Api.csproj")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        return Directory.GetCurrentDirectory();
    }
}
