#if !TURSO_DATABASE
// EF1001 is suppressed in this file on purpose: it derives from an internal type of the Sqlite provider
// (see TursoQueryTranslationPostprocessor for the rationale, #22).
#pragma warning disable EF1001

using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Sqlite.Metadata.Internal;

namespace EfTurso.Metadata.Internal;

/// <summary>
/// This is an internal API that supports the EfTurso infrastructure and not
/// subject to the same compatibility standards as public APIs.
/// The annotations of the Sqlite provider, and those of a vector index (#282): with them a migration creates the index, and
/// creates it again when an option changes.
/// </summary>
public class TursoAnnotationProvider(RelationalAnnotationProviderDependencies dependencies) : SqliteAnnotationProvider(dependencies)
{
    /// <inheritdoc />
    public override IEnumerable<IAnnotation> For(ITableIndex index, bool designTime)
    {
        ArgumentNullException.ThrowIfNull(index);
        var annotations = base.For(index, designTime);
        return designTime && index.MappedIndexes.Select(VectorIndexOptions.Read).FirstOrDefault(o => o is not null) is { } options
            ? annotations.Concat(options.ToAnnotations())
            : annotations;
    }
}

/// <summary>
/// This is an internal API that supports the EfTurso infrastructure and not
/// subject to the same compatibility standards as public APIs.
/// Says in a migration that a dropped index is a vector index, which a SQLite file does not have.
/// </summary>
public class TursoMigrationsAnnotationProvider(MigrationsAnnotationProviderDependencies dependencies) : MigrationsAnnotationProvider(dependencies)
{
    /// <inheritdoc />
    public override IEnumerable<IAnnotation> ForRemove(ITableIndex index)
    {
        ArgumentNullException.ThrowIfNull(index);
        return base.ForRemove(index).Concat(index.GetAnnotations().Where(a => a.Name == VectorIndexAnnotations.Metric));
    }
}
#endif
