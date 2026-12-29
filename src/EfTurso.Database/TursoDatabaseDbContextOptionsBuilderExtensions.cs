using System.Data.Common;
using Microsoft.EntityFrameworkCore.Infrastructure;

// ReSharper disable once CheckNamespace
namespace Microsoft.EntityFrameworkCore;

/// <summary>
/// Extension methods that configure a context for Turso Database, the engine written in Rust.
/// </summary>
public static class TursoDatabaseDbContextOptionsBuilderExtensions
{
    /// <summary>Configures the context to use a Turso Database.</summary>
    /// <param name="optionsBuilder">The builder of the options of the context.</param>
    /// <param name="connectionString">
    /// <c>Data Source=app.db</c> for a file, which <c>EnsureCreated</c> and <c>Migrate</c> create;
    /// <c>Server=turso://...;Token=...</c> for a remote database. A <c>:memory:</c> database ends with its connection, so
    /// open one and use the other overload.
    /// </param>
    /// <param name="tursoOptionsAction">More options.</param>
    /// <returns>The same builder.</returns>
    public static DbContextOptionsBuilder UseTursoDatabase(
        this DbContextOptionsBuilder optionsBuilder,
        string? connectionString,
        Action<TursoDbContextOptionsBuilder>? tursoOptionsAction = null)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);
        return Apply(optionsBuilder, (TursoOptionsExtension)GetOrCreateExtension(optionsBuilder).WithConnectionString(connectionString), tursoOptionsAction);
    }

    /// <summary>
    /// Configures the context to use a Turso Database, whose connection or connection string is set later, before the
    /// context is used.
    /// </summary>
    /// <param name="optionsBuilder">The builder of the options of the context.</param>
    /// <param name="tursoOptionsAction">More options.</param>
    /// <returns>The same builder.</returns>
    public static DbContextOptionsBuilder UseTursoDatabase(
        this DbContextOptionsBuilder optionsBuilder,
        Action<TursoDbContextOptionsBuilder>? tursoOptionsAction = null)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);
        return Apply(optionsBuilder, GetOrCreateExtension(optionsBuilder), tursoOptionsAction);
    }

    /// <summary>Configures the context to use a connection of <see cref="EfTurso.Database.Data.TursoDatabaseDataSource"/>.</summary>
    /// <param name="optionsBuilder">The builder of the options of the context.</param>
    /// <param name="connection">The connection. The application closes it, unless the context owns it.</param>
    /// <param name="contextOwnsConnection">Whether the context disposes the connection.</param>
    /// <param name="tursoOptionsAction">More options.</param>
    /// <returns>The same builder.</returns>
    public static DbContextOptionsBuilder UseTursoDatabase(
        this DbContextOptionsBuilder optionsBuilder,
        DbConnection connection,
        bool contextOwnsConnection = false,
        Action<TursoDbContextOptionsBuilder>? tursoOptionsAction = null)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);
        TursoConnectionGuard.Require(connection);
        return Apply(
            optionsBuilder, (TursoOptionsExtension)GetOrCreateExtension(optionsBuilder).WithConnection(connection, contextOwnsConnection), tursoOptionsAction);
    }

    /// <inheritdoc cref="UseTursoDatabase(DbContextOptionsBuilder, string?, Action{TursoDbContextOptionsBuilder}?)" />
    public static DbContextOptionsBuilder<TContext> UseTursoDatabase<TContext>(
        this DbContextOptionsBuilder<TContext> optionsBuilder,
        string? connectionString,
        Action<TursoDbContextOptionsBuilder>? tursoOptionsAction = null)
        where TContext : DbContext
        => (DbContextOptionsBuilder<TContext>)UseTursoDatabase((DbContextOptionsBuilder)optionsBuilder, connectionString, tursoOptionsAction);

    /// <inheritdoc cref="UseTursoDatabase(DbContextOptionsBuilder, DbConnection, bool, Action{TursoDbContextOptionsBuilder}?)" />
    public static DbContextOptionsBuilder<TContext> UseTursoDatabase<TContext>(
        this DbContextOptionsBuilder<TContext> optionsBuilder,
        DbConnection connection,
        bool contextOwnsConnection = false,
        Action<TursoDbContextOptionsBuilder>? tursoOptionsAction = null)
        where TContext : DbContext
        => (DbContextOptionsBuilder<TContext>)UseTursoDatabase(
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
