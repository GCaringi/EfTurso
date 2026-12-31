#if TURSO_DATABASE
using Microsoft.EntityFrameworkCore;
#endif
using Microsoft.EntityFrameworkCore.Diagnostics;

#if TURSO_DATABASE
// Not in Microsoft.EntityFrameworkCore: with EfTurso in the same application the calls would be ambiguous.
namespace EfTurso.Database;
#else
// ReSharper disable once CheckNamespace
namespace Microsoft.EntityFrameworkCore;
#endif

/// <summary>
/// The functions of Turso for LINQ queries, on <see cref="EF.Functions"/>. They have no result outside a query.
/// </summary>
/// <remarks>
/// The vectors are <c>float[]</c> properties with the column type <c>F32_BLOB(n)</c>, and all have the same number of values. If
/// one of the two is <see langword="null"/> the distance is NULL, which comes first in an ascending order: leave those rows
/// out with a <c>Where</c>.
/// </remarks>
public static class TursoDbFunctionsExtensions
{
    /// <summary>
    /// The cosine distance (<c>vector_distance_cos</c>): 0 for the same direction, 1 for unrelated vectors, 2 for opposite ones. The
    /// length of the vectors does not count.
    /// </summary>
    /// <param name="_">The <see cref="DbFunctions"/> instance.</param>
    /// <param name="left">A vector.</param>
    /// <param name="right">Another vector.</param>
    public static double VectorDistanceCosine(this DbFunctions _, float[]? left, float[]? right)
        => throw new InvalidOperationException(CoreStrings.FunctionOnClient(nameof(VectorDistanceCosine)));

    /// <summary>The Euclidean distance (<c>vector_distance_l2</c>): the length of the straight line between the two points.</summary>
    /// <param name="_">The <see cref="DbFunctions"/> instance.</param>
    /// <param name="left">A vector.</param>
    /// <param name="right">Another vector.</param>
    public static double VectorDistanceL2(this DbFunctions _, float[]? left, float[]? right)
        => throw new InvalidOperationException(CoreStrings.FunctionOnClient(nameof(VectorDistanceL2)));
#if TURSO_DATABASE

    /// <summary>
    /// The dot product with the opposite sign (<c>vector_distance_dot</c>), so that the closest vectors come first. Only Turso
    /// Database has it.
    /// </summary>
    /// <param name="_">The <see cref="DbFunctions"/> instance.</param>
    /// <param name="left">A vector.</param>
    /// <param name="right">Another vector.</param>
    public static double VectorDistanceDot(this DbFunctions _, float[]? left, float[]? right)
        => throw new InvalidOperationException(CoreStrings.FunctionOnClient(nameof(VectorDistanceDot)));
#endif
}
