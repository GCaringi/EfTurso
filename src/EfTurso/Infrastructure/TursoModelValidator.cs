// EF1001 is suppressed in this file on purpose: it derives from an internal type of the Sqlite provider
// (see TursoQueryTranslationPostprocessor for the rationale, #22).
#pragma warning disable EF1001

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Sqlite.Infrastructure.Internal;

#if TURSO_DATABASE
using EfTurso.Database.Metadata.Internal;

namespace EfTurso.Database.Infrastructure;
#else
using EfTurso.Metadata.Internal;

namespace EfTurso.Infrastructure;
#endif

/// <summary>
/// This is an internal API that supports the EfTurso infrastructure and not
/// subject to the same compatibility standards as public APIs.
/// The checks of the Sqlite provider, and those on vector indexes (#282). libSQL accepts a unique one and then crashes at the first
/// row, and explains the others badly.
/// </summary>
public class TursoModelValidator(ModelValidatorDependencies dependencies, RelationalModelValidatorDependencies relationalDependencies)
    : SqliteModelValidator(dependencies, relationalDependencies)
{
    /// <inheritdoc />
    public override void Validate(IModel model, IDiagnosticsLogger<DbLoggerCategory.Model.Validation> logger)
    {
        ArgumentNullException.ThrowIfNull(model);
        base.Validate(model, logger);
        foreach (var index in model.GetEntityTypes().SelectMany(e => e.GetDeclaredIndexes()))
        {
            if (index.FindAnnotation(VectorIndexAnnotations.Metric) is not null && FindProblem(index) is { } problem)
            {
                throw new InvalidOperationException(
                    $"The vector index on {index.DeclaringEntityType.DisplayName()}.{string.Join(", ", index.Properties.Select(p => p.Name))} {problem}");
            }
        }
    }

#if TURSO_DATABASE
    private static string? FindProblem(IIndex index)
        => "cannot be created: Turso Database has no vector indexes. Leave IsVectorIndex out for this provider, and order by "
            + "EF.Functions.VectorDistanceCosine or VectorDistanceL2.";
#else
    private static string? FindProblem(IIndex index)
    {
        if (index.Properties is not [var property])
        {
            return "has more than one property. It must have only the vector.";
        }

        if (!TursoVectorTypeMapping.TryParse(property.GetColumnType(), out var dimensions) || dimensions is null)
        {
            return $"is on a column of type {property.GetColumnType()}. Give it the type of a vector with its number of values, such as HasColumnType(\"F32_BLOB(384)\").";
        }

        if (index.IsUnique || index.GetFilter() is not null || index.IsDescending is not null)
        {
            return "is unique, descending or has a filter. A vector index can be none of these.";
        }

        if (index.GetDatabaseName() is { } name && !VectorIndexOptions.IsValidName(name))
        {
            return $"has the name '{name}'. libSQL only takes letters, digits and '_', and no digit at the start: choose another one with HasDatabaseName.";
        }

        return VectorIndexOptions.Read(index) is { CompressNeighbors: VectorCompression.Float1Bit, Metric: not VectorMetric.Cosine }
            ? "has the compression Float1Bit, which is only for VectorMetric.Cosine."
            : null;
    }
#endif
}
