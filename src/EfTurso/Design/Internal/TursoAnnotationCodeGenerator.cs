#if !TURSO_DATABASE
// EF1001 is suppressed in this file on purpose: it derives from an internal type of the Sqlite provider
// (see TursoQueryTranslationPostprocessor for the rationale, #22).
#pragma warning disable EF1001

using System.Reflection;
using EfTurso.Metadata.Internal;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Sqlite.Design.Internal;

namespace EfTurso.Design.Internal;

/// <summary>
/// This is an internal API that supports the EfTurso infrastructure and not
/// subject to the same compatibility standards as public APIs.
/// Writes <c>IsVectorIndex(...)</c> in the code of a snapshot and of a scaffolded context (#282).
/// </summary>
public class TursoAnnotationCodeGenerator(AnnotationCodeGeneratorDependencies dependencies) : SqliteAnnotationCodeGenerator(dependencies)
{
    private static readonly MethodInfo IsVectorIndex = typeof(TursoVectorIndexBuilderExtensions).GetMethod(
        nameof(TursoVectorIndexBuilderExtensions.IsVectorIndex),
        [typeof(IndexBuilder), typeof(VectorMetric), typeof(int?), typeof(VectorCompression?)])!;

    /// <inheritdoc />
    public override IReadOnlyList<MethodCallCodeFragment> GenerateFluentApiCalls(IIndex index, IDictionary<string, IAnnotation> annotations)
    {
        ArgumentNullException.ThrowIfNull(annotations);
        var options = VectorIndexOptions.Read(index);
        if (options is not null)
        {
            annotations.Remove(VectorIndexAnnotations.Metric);
            annotations.Remove(VectorIndexAnnotations.MaxNeighbors);
            annotations.Remove(VectorIndexAnnotations.CompressNeighbors);
        }

        var calls = base.GenerateFluentApiCalls(index, annotations);
        if (options is null)
        {
            return calls;
        }

        object?[] arguments = options switch
        {
            { CompressNeighbors: { } compression } => [options.Metric, options.MaxNeighbors, compression],
            { MaxNeighbors: { } count } => [options.Metric, count],
            _ => [options.Metric],
        };
        return [.. calls, new MethodCallCodeFragment(IsVectorIndex, arguments)];
    }
}
#endif
