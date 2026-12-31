using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query;

#if TURSO_DATABASE
namespace EfTurso.Database.Query.Internal;
#else
namespace EfTurso.Query.Internal;
#endif

/// <summary>
/// Keeps the queries with exact decimals apart from the others. Contexts that use one <c>IMemoryCache</c> of the application
/// share the compiled queries, whatever their options are.
/// </summary>
internal sealed class TursoCompiledQueryCacheKeyGenerator(
    CompiledQueryCacheKeyGeneratorDependencies dependencies,
    RelationalCompiledQueryCacheKeyGeneratorDependencies relationalDependencies,
    TursoSingletonOptions options)
    : RelationalCompiledQueryCacheKeyGenerator(dependencies, relationalDependencies)
{
    /// <inheritdoc />
    public override object GenerateCacheKey(Expression query, bool async)
        => (GenerateCacheKeyCore(query, async), options.ExactDecimals);
}
