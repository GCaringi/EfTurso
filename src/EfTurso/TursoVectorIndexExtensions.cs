#if !TURSO_DATABASE
using EfTurso.Metadata.Internal;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

// ReSharper disable once CheckNamespace
namespace Microsoft.EntityFrameworkCore;

/// <summary>How a vector index measures the distance.</summary>
public enum VectorMetric
{
    /// <summary>The cosine distance, as <see cref="TursoDbFunctionsExtensions.VectorDistanceCosine"/>.</summary>
    Cosine,

    /// <summary>The Euclidean distance, as <see cref="TursoDbFunctionsExtensions.VectorDistanceL2"/>.</summary>
    L2,
}

/// <summary>How a vector index keeps the copies of the neighbors of a row. The vectors of the table do not change.</summary>
public enum VectorCompression
{
    /// <summary>One bit for each value. Only for <see cref="VectorMetric.Cosine"/>.</summary>
    Float1Bit,

    /// <summary>One byte for each value.</summary>
    Float8,

    /// <summary>Two bytes for each value.</summary>
    Float16,

    /// <summary>Two bytes for each value, with the range of 32 bits and fewer digits.</summary>
    FloatB16,

    /// <summary>Four bytes for each value.</summary>
#pragma warning disable CA1720 // the name that libSQL gives it
    Float32,
#pragma warning restore CA1720
}

/// <summary>Vector indexes of libSQL in the model.</summary>
public static class TursoVectorIndexBuilderExtensions
{
    /// <summary>
    /// Makes the index a vector index of libSQL (<c>libsql_vector_idx</c>), which
    /// <see cref="TursoVectorSearchExtensions.VectorSearch"/> uses. It is on one <c>float[]</c> property with the column type
    /// <c>F32_BLOB(n)</c>.
    /// </summary>
    /// <remarks>
    /// Each row that is written also changes the rows of the index around it: many rows written instead of one, which Turso Cloud
    /// counts. A SQLite file has no such index: none is created there, and the search reads every row.
    /// </remarks>
    /// <param name="indexBuilder">The builder of the index.</param>
    /// <param name="metric">How the distance is measured.</param>
    /// <param name="maxNeighbors">
    /// How many neighbors each row has at most, or <see langword="null"/> for the default of libSQL. Fewer make the index smaller,
    /// and the search can miss rows.
    /// </param>
    /// <param name="compressNeighbors">How the neighbors are kept, or <see langword="null"/> for the type of the column.</param>
    /// <returns>The same builder.</returns>
    public static IndexBuilder IsVectorIndex(
        this IndexBuilder indexBuilder,
        VectorMetric metric = VectorMetric.Cosine,
        int? maxNeighbors = null,
        VectorCompression? compressNeighbors = null)
    {
        ArgumentNullException.ThrowIfNull(indexBuilder);
        if (maxNeighbors is { } count)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count, nameof(maxNeighbors));
        }

        new VectorIndexOptions(metric, maxNeighbors, compressNeighbors).WriteTo(indexBuilder.Metadata);
        return indexBuilder;
    }

    /// <inheritdoc cref="IsVectorIndex(IndexBuilder, VectorMetric, int?, VectorCompression?)"/>
    /// <typeparam name="TEntity">The type of the entity.</typeparam>
    public static IndexBuilder<TEntity> IsVectorIndex<TEntity>(
        this IndexBuilder<TEntity> indexBuilder,
        VectorMetric metric = VectorMetric.Cosine,
        int? maxNeighbors = null,
        VectorCompression? compressNeighbors = null)
        => (IndexBuilder<TEntity>)IsVectorIndex((IndexBuilder)indexBuilder, metric, maxNeighbors, compressNeighbors);
}
#endif
