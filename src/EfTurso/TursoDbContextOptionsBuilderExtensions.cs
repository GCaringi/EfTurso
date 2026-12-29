using System.Data.Common;
using EfTurso.Client;
using EfTurso.Infrastructure;
using Microsoft.EntityFrameworkCore.Infrastructure;

// ReSharper disable once CheckNamespace
namespace Microsoft.EntityFrameworkCore;

/// <summary>
/// Extension methods on <see cref="DbContextOptionsBuilder"/> to configure Turso/libSQL.
/// </summary>
public static class TursoDbContextOptionsBuilderExtensions
{
    /// <summary>
    /// Configures the context to connect to a Turso/libSQL database, but without initially setting
    /// any <see cref="DbConnection"/> or connection string.
    /// </summary>
    /// <remarks>
    /// The connection or connection string must be set before the <see cref="DbContext"/> is used to
    /// connect to a database, e.g. via <see cref="RelationalDatabaseFacadeExtensions.SetConnectionString"/>.
    /// </remarks>
    /// <param name="optionsBuilder">The builder being used to configure the context.</param>
    /// <param name="tursoOptionsAction">An optional action to allow additional Turso specific configuration.</param>
    /// <returns>The options builder so that further configuration can be chained.</returns>
    public static DbContextOptionsBuilder UseTurso(
        this DbContextOptionsBuilder optionsBuilder,
        Action<TursoDbContextOptionsBuilder>? tursoOptionsAction = null)
    {
        return Apply(optionsBuilder, GetOrCreateExtension(optionsBuilder), tursoOptionsAction);
    }

    /// <summary>
    /// Configures the context to connect to a Turso/libSQL database.
    /// </summary>
    /// <param name="optionsBuilder">The builder being used to configure the context.</param>
    /// <param name="connectionString">
    /// <c>Server=https://db-org.turso.io;Token=...</c> for a server, or <c>Data Source=app.db</c> for a local SQLite file,
    /// which <c>EnsureCreated</c> and <c>Migrate</c> create.
    /// </param>
    /// <param name="tursoOptionsAction">An optional action to allow additional Turso specific configuration.</param>
    /// <returns>The options builder so that further configuration can be chained.</returns>
    public static DbContextOptionsBuilder UseTurso(
        this DbContextOptionsBuilder optionsBuilder,
        string? connectionString,
        Action<TursoDbContextOptionsBuilder>? tursoOptionsAction = null)
    {
        var extension = (TursoOptionsExtension)GetOrCreateExtension(optionsBuilder).WithConnectionString(connectionString);
        return Apply(optionsBuilder, extension, tursoOptionsAction);
    }

    /// <summary>
    /// Configures the context to connect to a Turso/libSQL database.
    /// </summary>
    /// <param name="optionsBuilder">The builder being used to configure the context.</param>
    /// <param name="connection">An existing <see cref="TursoConnection"/> to be used to connect to the database.</param>
    /// <param name="tursoOptionsAction">An optional action to allow additional Turso specific configuration.</param>
    /// <returns>The options builder so that further configuration can be chained.</returns>
    public static DbContextOptionsBuilder UseTurso(
        this DbContextOptionsBuilder optionsBuilder,
        DbConnection connection,
        Action<TursoDbContextOptionsBuilder>? tursoOptionsAction = null)
        => UseTurso(optionsBuilder, connection, false, tursoOptionsAction);

    /// <summary>
    /// Configures the context to connect to a Turso/libSQL database.
    /// </summary>
    /// <param name="optionsBuilder">The builder being used to configure the context.</param>
    /// <param name="connection">An existing <see cref="TursoConnection"/> to be used to connect to the database.</param>
    /// <param name="contextOwnsConnection">Whether EF will take ownership of the connection and dispose it.</param>
    /// <param name="tursoOptionsAction">An optional action to allow additional Turso specific configuration.</param>
    /// <returns>The options builder so that further configuration can be chained.</returns>
    public static DbContextOptionsBuilder UseTurso(
        this DbContextOptionsBuilder optionsBuilder,
        DbConnection connection,
        bool contextOwnsConnection,
        Action<TursoDbContextOptionsBuilder>? tursoOptionsAction = null)
    {
        TursoConnectionGuard.Require(connection);

        var extension = (TursoOptionsExtension)GetOrCreateExtension(optionsBuilder).WithConnection(connection, contextOwnsConnection);
        return Apply(optionsBuilder, extension, tursoOptionsAction);
    }

    /// <summary>
    /// Configures the context to connect to a Turso/libSQL database, but without initially setting any
    /// <see cref="DbConnection"/> or connection string.
    /// </summary>
    /// <param name="optionsBuilder">The builder being used to configure the context.</param>
    /// <param name="tursoOptionsAction">An optional action to allow additional Turso specific configuration.</param>
    /// <returns>The options builder so that further configuration can be chained.</returns>
    public static DbContextOptionsBuilder<TContext> UseTurso<TContext>(
        this DbContextOptionsBuilder<TContext> optionsBuilder,
        Action<TursoDbContextOptionsBuilder>? tursoOptionsAction = null)
        where TContext : DbContext
        => (DbContextOptionsBuilder<TContext>)UseTurso((DbContextOptionsBuilder)optionsBuilder, tursoOptionsAction);

    /// <summary>
    /// Configures the context to connect to a Turso/libSQL database.
    /// </summary>
    /// <param name="optionsBuilder">The builder being used to configure the context.</param>
    /// <param name="connectionString">
    /// <c>Server=https://db-org.turso.io;Token=...</c> for a server, or <c>Data Source=app.db</c> for a local SQLite file,
    /// which <c>EnsureCreated</c> and <c>Migrate</c> create.
    /// </param>
    /// <param name="tursoOptionsAction">An optional action to allow additional Turso specific configuration.</param>
    /// <returns>The options builder so that further configuration can be chained.</returns>
    public static DbContextOptionsBuilder<TContext> UseTurso<TContext>(
        this DbContextOptionsBuilder<TContext> optionsBuilder,
        string? connectionString,
        Action<TursoDbContextOptionsBuilder>? tursoOptionsAction = null)
        where TContext : DbContext
        => (DbContextOptionsBuilder<TContext>)UseTurso((DbContextOptionsBuilder)optionsBuilder, connectionString, tursoOptionsAction);

    /// <summary>
    /// Configures the context to connect to a Turso/libSQL database.
    /// </summary>
    /// <param name="optionsBuilder">The builder being used to configure the context.</param>
    /// <param name="connection">An existing <see cref="TursoConnection"/> to be used to connect to the database.</param>
    /// <param name="tursoOptionsAction">An optional action to allow additional Turso specific configuration.</param>
    /// <returns>The options builder so that further configuration can be chained.</returns>
    public static DbContextOptionsBuilder<TContext> UseTurso<TContext>(
        this DbContextOptionsBuilder<TContext> optionsBuilder,
        DbConnection connection,
        Action<TursoDbContextOptionsBuilder>? tursoOptionsAction = null)
        where TContext : DbContext
        => (DbContextOptionsBuilder<TContext>)UseTurso((DbContextOptionsBuilder)optionsBuilder, connection, tursoOptionsAction);

    /// <summary>
    /// Configures the context to connect to a Turso/libSQL database.
    /// </summary>
    /// <param name="optionsBuilder">The builder being used to configure the context.</param>
    /// <param name="connection">An existing <see cref="TursoConnection"/> to be used to connect to the database.</param>
    /// <param name="contextOwnsConnection">Whether EF will take ownership of the connection and dispose it.</param>
    /// <param name="tursoOptionsAction">An optional action to allow additional Turso specific configuration.</param>
    /// <returns>The options builder so that further configuration can be chained.</returns>
    public static DbContextOptionsBuilder<TContext> UseTurso<TContext>(
        this DbContextOptionsBuilder<TContext> optionsBuilder,
        DbConnection connection,
        bool contextOwnsConnection,
        Action<TursoDbContextOptionsBuilder>? tursoOptionsAction = null)
        where TContext : DbContext
        => (DbContextOptionsBuilder<TContext>)UseTurso(
            (DbContextOptionsBuilder)optionsBuilder, connection, contextOwnsConnection, tursoOptionsAction);

    private static TursoOptionsExtension GetOrCreateExtension(DbContextOptionsBuilder options)
        => options.Options.FindExtension<TursoOptionsExtension>() ?? new TursoOptionsExtension();

    private static DbContextOptionsBuilder Apply(
        DbContextOptionsBuilder optionsBuilder,
        TursoOptionsExtension extension,
        Action<TursoDbContextOptionsBuilder>? tursoOptionsAction)
    {
        ((IDbContextOptionsBuilderInfrastructure)optionsBuilder).AddOrUpdateExtension(extension);

        UseDefaultWarningConfiguration(optionsBuilder);

        tursoOptionsAction?.Invoke(new TursoDbContextOptionsBuilder(optionsBuilder));

        return optionsBuilder;
    }

    // Adds the relational provider's default warning configuration (it is not the EF method ConfigureWarnings).
    private static void UseDefaultWarningConfiguration(DbContextOptionsBuilder optionsBuilder)
    {
        var coreOptionsExtension
            = optionsBuilder.Options.FindExtension<CoreOptionsExtension>()
            ?? new CoreOptionsExtension();

        coreOptionsExtension = RelationalOptionsExtension.WithDefaultWarningConfiguration(coreOptionsExtension);

        ((IDbContextOptionsBuilderInfrastructure)optionsBuilder).AddOrUpdateExtension(coreOptionsExtension);
    }
}
