using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Extension methods for adding Turso/libSQL services to the DI container.
/// </summary>
public static class TursoServiceCollectionExtensions
{
    /// <summary>
    /// Registers all Turso/libSQL EF Core provider services.
    /// </summary>
    public static IServiceCollection AddEntityFrameworkTurso(this IServiceCollection services)
    {
        // Register the relational connection (the only service we must replace)
        // All other services (type mapping, SQL generation, query translation, migrations)
        // are inherited from Microsoft.EntityFrameworkCore.Sqlite.
        //
        // TODO: Register TursoConnectionFactory / IRelationalConnection when implemented.
        // services.TryAddSingleton<IRelationalConnection, TursoRelationalConnection>();

        return services;
    }
}
