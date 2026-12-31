using Microsoft.EntityFrameworkCore.Query;

#if TURSO_DATABASE
namespace EfTurso.Database.Query.Internal;
#else
namespace EfTurso.Query.Internal;
#endif

/// <summary>
/// Creates <see cref="TursoQuerySqlGenerator" /> instances.
/// </summary>
public class TursoQuerySqlGeneratorFactory : IQuerySqlGeneratorFactory
{
    /// <summary>
    /// This is an internal API that supports the EfTurso infrastructure and not
    /// subject to the same compatibility standards as public APIs.
    /// </summary>
    public TursoQuerySqlGeneratorFactory(QuerySqlGeneratorDependencies dependencies, TursoSingletonOptions options)
    {
        Dependencies = dependencies;
        Options = options;
    }

    /// <summary>The options of the provider.</summary>
    protected virtual TursoSingletonOptions Options { get; }

    /// <summary>
    /// Relational provider-specific dependencies for this service.
    /// </summary>
    protected virtual QuerySqlGeneratorDependencies Dependencies { get; }

    /// <inheritdoc />
    public virtual QuerySqlGenerator Create()
        => new TursoQuerySqlGenerator(Dependencies, Options.ExactDecimals);
}
