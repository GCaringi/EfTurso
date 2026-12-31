// EF1001 is suppressed in this file on purpose: the provider reuses internal types of
// Microsoft.EntityFrameworkCore.Sqlite (the whole Sqlite translation and migrations layer) instead of
// copying them. The suppression is limited to this file, so a new EF1001 anywhere else stays visible.
// The dependency is pinned to a version range (EfCoreVersion in EfTurso.csproj) and the weekly
// "EF Core latest patch" workflow plus the service parity test catch upstream changes (#22).
#pragma warning disable EF1001

using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Metadata.Conventions.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Sqlite.Diagnostics.Internal;
#if TURSO_DATABASE
using Microsoft.EntityFrameworkCore.Sqlite.Metadata.Internal;
#else
using EfTurso.Metadata.Internal;
#endif
using Microsoft.EntityFrameworkCore.Sqlite.Query.Internal;
using Microsoft.EntityFrameworkCore.Sqlite.Storage.Internal;
using Microsoft.EntityFrameworkCore.Sqlite.Update.Internal;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Update;

// ReSharper disable once CheckNamespace
namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Turso/libSQL specific extension methods for <see cref="IServiceCollection" />.
/// </summary>
#if TURSO_DATABASE
public static class TursoDatabaseServiceCollectionExtensions
#else
public static class TursoServiceCollectionExtensions
#endif
{
    /// <summary>
    /// Registers all Turso/libSQL EF Core provider services.
    /// </summary>
    /// <remarks>
    /// Mirrors <c>SqliteServiceCollectionExtensions.AddEntityFrameworkSqlite</c>:
    /// every Sqlite service (type mapping, SQL generation, query translation, migrations) is reused
    /// as-is, and these are replaced with Turso types:
    /// <list type="bullet">
    /// <item><see cref="ITursoRelationalConnection"/> / <see cref="TursoRelationalConnection"/> instead of the Sqlite connection,</item>
    /// <item><see cref="TursoDatabaseCreator"/> instead of the Sqlite database creator,</item>
    /// <item><see cref="TursoModificationCommandBatchFactory"/>, which sends several rows of <c>SaveChanges</c> per request,</item>
    /// <item><see cref="TursoTypeMappingSource"/> and <see cref="TursoMethodCallTranslatorProvider"/>, which add vectors,</item>
    /// <item><see cref="TursoModelValidator"/>, and in <c>EfTurso</c> the migrations services, for vector indexes,</item>
    /// <item><see cref="TursoCompiledQueryCacheKeyGenerator"/>, for the queries with exact decimals,</item>
    /// <item><see cref="TursoOptionsExtension"/> as the provider identifier.</item>
    /// </list>
    /// </remarks>
    /// <param name="services">The <see cref="IServiceCollection" /> to add services to.</param>
    /// <returns>The same service collection so that multiple calls can be chained.</returns>
#if TURSO_DATABASE
    public static IServiceCollection AddEntityFrameworkTursoDatabase(this IServiceCollection services)
#else
    public static IServiceCollection AddEntityFrameworkTurso(this IServiceCollection services)
#endif
    {
        var builder = new EntityFrameworkRelationalServicesBuilder(services)
            .TryAdd<LoggingDefinitions, SqliteLoggingDefinitions>()
            .TryAdd<IDatabaseProvider, DatabaseProvider<TursoOptionsExtension>>()
            .TryAdd<IRelationalTypeMappingSource, TursoTypeMappingSource>()
            .TryAdd<ISqlGenerationHelper, SqliteSqlGenerationHelper>()
#if TURSO_DATABASE
            .TryAdd<IRelationalAnnotationProvider, SqliteAnnotationProvider>()
            .TryAdd<IMigrationsSqlGenerator, SqliteMigrationsSqlGenerator>()
#else
            .TryAdd<IRelationalAnnotationProvider, TursoAnnotationProvider>()
            .TryAdd<IMigrationsAnnotationProvider, TursoMigrationsAnnotationProvider>()
            .TryAdd<IMigrationsSqlGenerator, TursoMigrationsSqlGenerator>()
#endif
            .TryAdd<IModelValidator, TursoModelValidator>()
            .TryAdd<IProviderConventionSetBuilder, SqliteConventionSetBuilder>()
            .TryAdd<IModificationCommandBatchFactory, TursoModificationCommandBatchFactory>()
            .TryAdd<IModificationCommandFactory, SqliteModificationCommandFactory>()
            .TryAdd<IRelationalConnection>(p => p.GetRequiredService<ITursoRelationalConnection>())
            .TryAdd<IRelationalDatabaseCreator, TursoDatabaseCreator>()
            .TryAdd<IHistoryRepository, TursoHistoryRepository>()
            .TryAdd<IRelationalQueryStringFactory, SqliteQueryStringFactory>()
            .TryAdd<IQueryCompilationContextFactory, SqliteQueryCompilationContextFactory>()
            .TryAdd<IMethodCallTranslatorProvider, TursoMethodCallTranslatorProvider>()
            .TryAdd<IAggregateMethodCallTranslatorProvider, SqliteAggregateMethodCallTranslatorProvider>()
            .TryAdd<IMemberTranslatorProvider, SqliteMemberTranslatorProvider>()
#if TURSO_DATABASE
            .TryAdd<IQuerySqlGeneratorFactory, TursoDatabaseQuerySqlGeneratorFactory>()
#else
            .TryAdd<IQuerySqlGeneratorFactory, TursoQuerySqlGeneratorFactory>()
#endif
            .TryAdd<IQueryableMethodTranslatingExpressionVisitorFactory, SqliteQueryableMethodTranslatingExpressionVisitorFactory>()
            .TryAdd<IRelationalSqlTranslatingExpressionVisitorFactory, SqliteSqlTranslatingExpressionVisitorFactory>()
            .TryAdd<IQueryTranslationPostprocessorFactory, TursoQueryTranslationPostprocessorFactory>()
            .TryAdd<IUpdateSqlGenerator, SqliteUpdateSqlGenerator>()
            .TryAdd<ISqlExpressionFactory, SqliteSqlExpressionFactory>()
            .TryAdd<IRelationalParameterBasedSqlProcessorFactory, SqliteParameterBasedSqlProcessorFactory>()
            .TryAdd<ICompiledQueryCacheKeyGenerator, TursoCompiledQueryCacheKeyGenerator>()
            .TryAdd<ISingletonOptions, TursoSingletonOptions>(p => p.GetRequiredService<TursoSingletonOptions>())
            .TryAddProviderSpecificServices(b => b
                .TryAddSingleton<TursoSingletonOptions, TursoSingletonOptions>()
                .TryAddScoped<ITursoRelationalConnection, TursoRelationalConnection>())
            .TryAddCoreServices();

        return services;
    }
}
