using Microsoft.EntityFrameworkCore.Query;

#if TURSO_DATABASE
namespace EfTurso.Database.Query.Internal;
#else
namespace EfTurso.Query.Internal;
#endif

/// <summary>
/// Creates <see cref="TursoQueryTranslationPostprocessor" /> instances.
/// </summary>
public class TursoQueryTranslationPostprocessorFactory : IQueryTranslationPostprocessorFactory
{
    /// <summary>
    /// This is an internal API that supports the EfTurso infrastructure and not
    /// subject to the same compatibility standards as public APIs.
    /// </summary>
    public TursoQueryTranslationPostprocessorFactory(
        QueryTranslationPostprocessorDependencies dependencies,
        RelationalQueryTranslationPostprocessorDependencies relationalDependencies)
    {
        Dependencies = dependencies;
        RelationalDependencies = relationalDependencies;
    }

    /// <summary>Dependencies for this service.</summary>
    protected virtual QueryTranslationPostprocessorDependencies Dependencies { get; }

    /// <summary>Relational provider-specific dependencies for this service.</summary>
    protected virtual RelationalQueryTranslationPostprocessorDependencies RelationalDependencies { get; }

    /// <inheritdoc />
    public virtual QueryTranslationPostprocessor Create(QueryCompilationContext queryCompilationContext)
        => new TursoQueryTranslationPostprocessor(
            Dependencies,
            RelationalDependencies,
            (RelationalQueryCompilationContext)queryCompilationContext);
}
