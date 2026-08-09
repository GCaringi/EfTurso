using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;

namespace Turso.Sample.Api.Data;

/// <summary>
/// Factory design-time per <see cref="AppDbContext"/>, usata da `dotnet ef` per costruire il
/// context senza avviare l'host web:
///
///   dotnet ef migrations add InitialCreate --project samples/Turso.Sample.Api
///   dotnet ef database update             --project samples/Turso.Sample.Api
///
/// Le credenziali vengono risolte dalle stesse fonti dell'app (vedi <see cref="TursoConnection"/>):
/// env vars TURSO_URL/TURSO_TOKEN, appsettings.json / appsettings.local.json (sezione Turso o
/// ConnectionStrings:Turso). <c>migrations add</c> non si connette mai al database, quindi in
/// assenza di credenziali usa placeholder innocui.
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
            // Placeholder solo per `migrations add`; `database update` esige credenziali reali.
            ?? "Server=https://design-time.invalid;Token=design-time-token";

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseTurso(connectionString)
            .Options;

        return new AppDbContext(options);
    }

    /// <summary>
    /// `dotnet ef` può essere lanciato da qualsiasi cartella (es. dalla root del repo):
    /// risale dalla cartella di output (bin/...) fino a trovare la cartella del progetto,
    /// così appsettings.json viene letto anche con `--project samples/Turso.Sample.Api`.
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
