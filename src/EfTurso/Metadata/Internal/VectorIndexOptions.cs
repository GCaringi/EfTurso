#if !TURSO_DATABASE
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

#endif
#if TURSO_DATABASE
namespace EfTurso.Database.Metadata.Internal;
#else
namespace EfTurso.Metadata.Internal;
#endif

/// <summary>The names of the annotations of a vector index (#282). A migration has them in its code: they must not change.</summary>
internal static class VectorIndexAnnotations
{
    public const string Metric = "Turso:VectorMetric";
    public const string MaxNeighbors = "Turso:VectorMaxNeighbors";
    public const string CompressNeighbors = "Turso:VectorCompressNeighbors";
}
#if !TURSO_DATABASE

/// <summary>The options of a vector index, in the annotations of the model and in the SQL of libSQL.</summary>
internal sealed record VectorIndexOptions(VectorMetric Metric, int? MaxNeighbors, VectorCompression? CompressNeighbors)
{
    /// <summary>The options, or <see langword="null"/> if the index is not a vector index.</summary>
    public static VectorIndexOptions? Read(IReadOnlyAnnotatable annotatable)
        => annotatable.FindAnnotation(VectorIndexAnnotations.Metric)?.Value is string metric
            ? new VectorIndexOptions(
                Enum.Parse<VectorMetric>(metric, ignoreCase: true),
                annotatable.FindAnnotation(VectorIndexAnnotations.MaxNeighbors)?.Value as int?,
                annotatable.FindAnnotation(VectorIndexAnnotations.CompressNeighbors)?.Value is string compression
                    ? Enum.Parse<VectorCompression>(compression, ignoreCase: true)
                    : null)
            : null;

    /// <summary>The options as annotations, with the words of libSQL as values.</summary>
    public IEnumerable<IAnnotation> ToAnnotations()
    {
        yield return new Annotation(VectorIndexAnnotations.Metric, Word(Metric));
        if (MaxNeighbors is { } count)
        {
            yield return new Annotation(VectorIndexAnnotations.MaxNeighbors, count);
        }

        if (CompressNeighbors is { } compression)
        {
            yield return new Annotation(VectorIndexAnnotations.CompressNeighbors, Word(compression));
        }
    }

    /// <summary>Puts the options on an index, instead of those it has.</summary>
    public void WriteTo(IMutableAnnotatable annotatable)
    {
        annotatable.RemoveAnnotation(VectorIndexAnnotations.MaxNeighbors);
        annotatable.RemoveAnnotation(VectorIndexAnnotations.CompressNeighbors);
        foreach (var annotation in ToAnnotations())
        {
            annotatable.SetAnnotation(annotation.Name, annotation.Value);
        }
    }

    /// <summary>What <c>CREATE INDEX</c> has between the parentheses.</summary>
    /// <param name="column">The name of the column, in quotes.</param>
    public string ToSql(string column)
        => $"libsql_vector_idx({column}, 'metric={Word(Metric)}'"
            + (MaxNeighbors is { } count ? string.Create(CultureInfo.InvariantCulture, $", 'max_neighbors={count}'") : null)
            + (CompressNeighbors is { } compression ? $", 'compress_neighbors={Word(compression)}'" : null)
            + ")";

    /// <summary>
    /// Reads the options as they are written in <c>CREATE INDEX</c>. <see langword="null"/> if there is one that the model does not have.
    /// </summary>
    public static VectorIndexOptions? Parse(IEnumerable<string> options)
    {
        var result = new VectorIndexOptions(VectorMetric.Cosine, null, null); // cosine is the default of libSQL
        foreach (var option in options)
        {
            var separator = option.IndexOf('=', StringComparison.Ordinal);
            var (name, value) = separator < 0 ? (option, "") : (option[..separator].Trim(), option[(separator + 1)..].Trim());
            if (name.Equals("metric", StringComparison.OrdinalIgnoreCase) && TryWord<VectorMetric>(value) is { } metric)
            {
                result = result with { Metric = metric };
            }
            else if (name.Equals("max_neighbors", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var count))
            {
                result = result with { MaxNeighbors = count };
            }
            else if (name.Equals("compress_neighbors", StringComparison.OrdinalIgnoreCase) && TryWord<VectorCompression>(value) is { } compression)
            {
                result = result with { CompressNeighbors = compression };
            }
            else if (!(name.Equals("type", StringComparison.OrdinalIgnoreCase) && value.Equals("diskann", StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }
        }

        return result;
    }

    /// <summary>
    /// Whether libSQL can have a vector index with this name. It makes a table of the same name without quotes: with a space or a hyphen
    /// it answers "unable to initialize diskann".
    /// </summary>
    public static bool IsValidName(string name)
        => name.Length > 0 && !char.IsAsciiDigit(name[0]) && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '$' || c >= 0x80);

    private static string Word<T>(T value)
        where T : struct, Enum
        => value.ToString().ToLowerInvariant();

    private static T? TryWord<T>(string value)
        where T : struct, Enum
        => Enum.GetValues<T>().Where(v => Word(v).Equals(value, StringComparison.OrdinalIgnoreCase)).Select(v => (T?)v).FirstOrDefault();
}
#endif
