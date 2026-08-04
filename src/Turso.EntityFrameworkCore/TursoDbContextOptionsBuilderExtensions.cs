using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Turso.EntityFrameworkCore.Infrastructure;

namespace Turso.EntityFrameworkCore;

/// <summary>
/// Extension methods on <see cref="DbContextOptionsBuilder"/> to configure Turso/libSQL.
/// </summary>
public static class TursoDbContextOptionsBuilderExtensions
{
    /// <summary>
    /// Configures the DbContext to connect to Turso/libSQL.
    /// </summary>
    /// <param name="optionsBuilder">The options builder.</param>
    /// <param name="connectionString">
    /// The Turso connection string (e.g. "Server=https://db-org.turso.io;Token=...").
    /// </param>
    /// <returns>The options builder for chaining.</returns>
    public static DbContextOptionsBuilder UseTurso(
        this DbContextOptionsBuilder optionsBuilder,
        string connectionString)
    {
        var extension = new TursoOptionsExtension(connectionString);
        ((IDbContextOptionsBuilderInfrastructure)optionsBuilder).AddOrUpdateExtension(extension);
        return optionsBuilder;
    }

    /// <summary>
    /// Configures the DbContext to connect to Turso/libSQL.
    /// Uses the connection string from the configuration or a default local server.
    /// </summary>
    public static DbContextOptionsBuilder UseTurso(
        this DbContextOptionsBuilder optionsBuilder)
    {
        var extension = new TursoOptionsExtension(null);
        ((IDbContextOptionsBuilderInfrastructure)optionsBuilder).AddOrUpdateExtension(extension);
        return optionsBuilder;
    }
}
