// EF1001 is suppressed in this file on purpose: the provider reuses internal types of
// Microsoft.EntityFrameworkCore.Sqlite (the whole Sqlite translation and migrations layer) instead of
// copying them. The suppression is limited to the files that use them, so a new EF1001 anywhere else
// stays visible. The dependency is pinned to a version range (EfCoreVersion in EfTurso.csproj) and the
// weekly "EF Core latest patch" workflow plus the service parity test catch upstream changes (#22).
#pragma warning disable EF1001

using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Sqlite.Query.Internal;

#if TURSO_DATABASE
namespace EfTurso.Database.Query.Internal;
#else
namespace EfTurso.Query.Internal;
#endif

/// <summary>
/// Query translation postprocessor for Turso Cloud: after translation, and before the Sqlite
/// postprocessing, rewrites the <c>ef_*</c> decimal helper functions once over the whole query
/// (see <see cref="TursoDecimalFunctionRewriter" />). With exact decimals the functions exist, and stay.
/// </summary>
public class TursoQueryTranslationPostprocessor : SqliteQueryTranslationPostprocessor
{
    private readonly RelationalQueryTranslationPostprocessorDependencies _relationalDependencies;

    /// <summary>
    /// This is an internal API that supports the EfTurso infrastructure and not
    /// subject to the same compatibility standards as public APIs.
    /// </summary>
    public TursoQueryTranslationPostprocessor(
        QueryTranslationPostprocessorDependencies dependencies,
        RelationalQueryTranslationPostprocessorDependencies relationalDependencies,
        RelationalQueryCompilationContext queryCompilationContext)
        : base(dependencies, relationalDependencies, queryCompilationContext)
        => _relationalDependencies = relationalDependencies;

    /// <inheritdoc />
    public override Expression Process(Expression query)
        => base.Process(
            QueryCompilationContext.ContextOptions.FindExtension<TursoOptionsExtension>() is { ExactDecimals: true }
                ? query
                : new TursoDecimalFunctionRewriter(
                    _relationalDependencies.SqlExpressionFactory,
                    _relationalDependencies.TypeMappingSource).Visit(query));
}
