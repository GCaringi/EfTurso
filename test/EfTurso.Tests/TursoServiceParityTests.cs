using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace EfTurso.Tests;

/// <summary>
/// Compares the services registered by <c>AddEntityFrameworkTurso()</c> with the ones registered by
/// <c>AddEntityFrameworkSqlite()</c>. The Turso provider copies the Sqlite registrations by hand, so a new
/// or changed Sqlite service in a later EF Core patch would otherwise go unnoticed until runtime (#22).
/// </summary>
public class TursoServiceParityTests(ITestOutputHelper output)
{
    private static Dictionary<Type, (string Implementation, ServiceLifetime Lifetime)> Describe(IServiceCollection services)
        => services
            .GroupBy(d => d.ServiceType)
            .ToDictionary(
                g => g.Key,
                g =>
                {
                    var d = g.Last();
                    var implementation = d.ImplementationType?.FullName
                        ?? (d.ImplementationInstance is not null ? d.ImplementationInstance.GetType().FullName : "<factory>");
                    return (implementation!, d.Lifetime);
                });

    /// <summary>The services that intentionally differ: only the connection layer is replaced with Turso types.</summary>
    private static readonly HashSet<string> ExpectedDifferences =
    [
        // Provider identity and connection layer.
        "Microsoft.EntityFrameworkCore.Storage.IDatabaseProvider",
        "Microsoft.EntityFrameworkCore.Storage.IRelationalDatabaseCreator",
        typeof(ITursoRelationalConnection).FullName!,
        "Microsoft.EntityFrameworkCore.Sqlite.Storage.Internal.ISqliteRelationalConnection",
        // Turso replacements of Sqlite services (migration lock over Hrana, decimal rewriting).
        "Microsoft.EntityFrameworkCore.Migrations.IHistoryRepository",
        "Microsoft.EntityFrameworkCore.Query.IQueryTranslationPostprocessorFactory",
        "Microsoft.EntityFrameworkCore.Query.IQuerySqlGeneratorFactory",
        // The option for exact decimals (#280).
        typeof(TursoSingletonOptions).FullName!,
        "Microsoft.EntityFrameworkCore.Infrastructure.ISingletonOptions",
        "Microsoft.EntityFrameworkCore.Query.ICompiledQueryCacheKeyGenerator",
        // Vectors (#281).
        "Microsoft.EntityFrameworkCore.Storage.IRelationalTypeMappingSource",
        "Microsoft.EntityFrameworkCore.Query.IMethodCallTranslatorProvider",
        // Vector indexes (#282).
        "Microsoft.EntityFrameworkCore.Infrastructure.IModelValidator",
        "Microsoft.EntityFrameworkCore.Metadata.IRelationalAnnotationProvider",
        "Microsoft.EntityFrameworkCore.Migrations.IMigrationsAnnotationProvider",
        "Microsoft.EntityFrameworkCore.Migrations.IMigrationsSqlGenerator",
        // Several modification commands per request instead of one (#143).
        "Microsoft.EntityFrameworkCore.Update.IModificationCommandBatchFactory",
    ];

    [Fact]
    public void Turso_registers_the_same_services_as_Sqlite_except_the_intended_ones()
    {
        var turso = Describe(new ServiceCollection().AddEntityFrameworkTurso());
        var sqlite = Describe(new ServiceCollection().AddEntityFrameworkSqlite());

        var differences = new List<string>();

        foreach (var (type, sqliteService) in sqlite)
        {
            if (!turso.TryGetValue(type, out var tursoService))
            {
                differences.Add($"{type.FullName}: registered by Sqlite only ({sqliteService.Implementation})");
            }
            else if (tursoService != sqliteService)
            {
                differences.Add($"{type.FullName}: Turso={tursoService.Implementation}/{tursoService.Lifetime} Sqlite={sqliteService.Implementation}/{sqliteService.Lifetime}");
            }
        }

        foreach (var (type, tursoService) in turso)
        {
            if (!sqlite.ContainsKey(type))
            {
                differences.Add($"{type.FullName}: registered by Turso only ({tursoService.Implementation})");
            }
        }

        foreach (var difference in differences.Order())
        {
            output.WriteLine(difference);
        }

        var unexpected = differences
            .Where(d => !ExpectedDifferences.Contains(d[..d.IndexOf(':')]))
            .Order()
            .ToList();

        Assert.True(unexpected.Count == 0, "Unexpected differences:" + Environment.NewLine + string.Join(Environment.NewLine, unexpected));
    }
}
