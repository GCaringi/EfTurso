// EF1001 is suppressed in this file on purpose: the provider reuses internal types of
// Microsoft.EntityFrameworkCore.Sqlite (the whole Sqlite translation and migrations layer) instead of
// copying them. The suppression is limited to this file, so a new EF1001 anywhere else stays visible.
// The dependency is pinned to a version range (EfCoreVersion in EfTurso.csproj) and the weekly
// "EF Core latest patch" workflow plus the service parity test catch upstream changes (#22).
#pragma warning disable EF1001

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Metadata.Conventions.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Internal;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.Internal;
using Microsoft.EntityFrameworkCore.Sqlite.Diagnostics.Internal;
using Microsoft.EntityFrameworkCore.Sqlite.Infrastructure.Internal;
using Microsoft.EntityFrameworkCore.Sqlite.Metadata.Internal;
using Microsoft.EntityFrameworkCore.Sqlite.Migrations.Internal;
using Microsoft.EntityFrameworkCore.Sqlite.Query.Internal;
using Microsoft.EntityFrameworkCore.Sqlite.Storage.Internal;
using Microsoft.EntityFrameworkCore.Sqlite.Update.Internal;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Update;
using EfTurso.Infrastructure;
using EfTurso.Migrations.Internal;
using EfTurso.Query.Internal;

// ReSharper disable once CheckNamespace
namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Turso/libSQL specific extension methods for <see cref="IServiceCollection" />.
/// </summary>
public static class TursoServiceCollectionExtensions
{
    /// <summary>
    /// Registers all Turso/libSQL EF Core provider services.
    /// </summary>
    /// <remarks>
    /// Mirrors <c>SqliteServiceCollectionExtensions.AddEntityFrameworkSqlite</c>:
    /// every Sqlite service (type mapping, SQL generation, query translation, migrations) is reused
    /// as-is, and only the connection layer is replaced with Turso types:
    /// <list type="bullet">
    /// <item><see cref="ITursoRelationalConnection"/> / <see cref="TursoRelationalConnection"/> instead of the Sqlite connection,</item>
    /// <item><see cref="TursoDatabaseCreator"/> instead of the Sqlite database creator,</item>
    /// <item><see cref="TursoOptionsExtension"/> as the provider identifier.</item>
    /// </list>
    /// </remarks>
    /// <param name="services">The <see cref="IServiceCollection" /> to add services to.</param>
    /// <returns>The same service collection so that multiple calls can be chained.</returns>
    public static IServiceCollection AddEntityFrameworkTurso(this IServiceCollection services)
    {
        var builder = new EntityFrameworkRelationalServicesBuilder(services)
            .TryAdd<LoggingDefinitions, SqliteLoggingDefinitions>()
            .TryAdd<IDatabaseProvider, DatabaseProvider<TursoOptionsExtension>>()
            .TryAdd<IRelationalTypeMappingSource, SqliteTypeMappingSource>()
            .TryAdd<ISqlGenerationHelper, SqliteSqlGenerationHelper>()
            .TryAdd<IRelationalAnnotationProvider, SqliteAnnotationProvider>()
            .TryAdd<IModelValidator, SqliteModelValidator>()
            .TryAdd<IProviderConventionSetBuilder, SqliteConventionSetBuilder>()
            .TryAdd<IModificationCommandBatchFactory, SqliteModificationCommandBatchFactory>()
            .TryAdd<IModificationCommandFactory, SqliteModificationCommandFactory>()
            .TryAdd<IRelationalConnection>(p => p.GetRequiredService<ITursoRelationalConnection>())
            .TryAdd<IMigrationsSqlGenerator, SqliteMigrationsSqlGenerator>()
            .TryAdd<IRelationalDatabaseCreator, TursoDatabaseCreator>()
            .TryAdd<IHistoryRepository, TursoHistoryRepository>()
            .TryAdd<IRelationalQueryStringFactory, SqliteQueryStringFactory>()
            .TryAdd<IQueryCompilationContextFactory, SqliteQueryCompilationContextFactory>()
            .TryAdd<IMethodCallTranslatorProvider, SqliteMethodCallTranslatorProvider>()
            .TryAdd<IAggregateMethodCallTranslatorProvider, SqliteAggregateMethodCallTranslatorProvider>()
            .TryAdd<IMemberTranslatorProvider, SqliteMemberTranslatorProvider>()
            .TryAdd<IQuerySqlGeneratorFactory, SqliteQuerySqlGeneratorFactory>()
            .TryAdd<IQueryableMethodTranslatingExpressionVisitorFactory, SqliteQueryableMethodTranslatingExpressionVisitorFactory>()
            .TryAdd<IRelationalSqlTranslatingExpressionVisitorFactory, TursoSqlTranslatingExpressionVisitorFactory>()
            .TryAdd<IQueryTranslationPostprocessorFactory, SqliteQueryTranslationPostprocessorFactory>()
            .TryAdd<IUpdateSqlGenerator, SqliteUpdateSqlGenerator>()
            .TryAdd<ISqlExpressionFactory, SqliteSqlExpressionFactory>()
            .TryAdd<IRelationalParameterBasedSqlProcessorFactory, SqliteParameterBasedSqlProcessorFactory>()
            .TryAddProviderSpecificServices(b => b.TryAddScoped<ITursoRelationalConnection, TursoRelationalConnection>())
            .TryAddCoreServices();

        return services;
    }
}
