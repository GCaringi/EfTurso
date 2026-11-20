using Microsoft.EntityFrameworkCore.Query;

namespace EfTurso.Query.Internal;

/// <summary>
/// Creates <see cref="TursoQuerySqlGenerator" /> instances.
/// </summary>
public class TursoQuerySqlGeneratorFactory : IQuerySqlGeneratorFactory
{
    /// <summary>
    /// This is an internal API that supports the EfTurso infrastructure and not
    /// subject to the same compatibility standards as public APIs.
    /// </summary>
    public TursoQuerySqlGeneratorFactory(QuerySqlGeneratorDependencies dependencies)
        => Dependencies = dependencies;

    /// <summary>
    /// Relational provider-specific dependencies for this service.
    /// </summary>
    protected virtual QuerySqlGeneratorDependencies Dependencies { get; }

    /// <inheritdoc />
    public virtual QuerySqlGenerator Create()
        => new TursoQuerySqlGenerator(Dependencies);
}
