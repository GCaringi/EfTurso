using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace EfTurso.Data;

/// <summary>
/// The vector functions of libSQL, which SQLite does not have (#283): the same names, the same bytes and the same results,
/// so that a query, or a file, can move between the two. Only for vectors of 32-bit numbers, the ones of <c>F32_BLOB</c>.
/// </summary>
internal static class SqliteVectors
{
    private const int Size = sizeof(float);

    private static readonly SearchValues<byte> NumberCharacters = SearchValues.Create("0123456789+-.eE"u8);

    /// <summary>Checks the bytes of a vector: 4 for each value, in little-endian order, and nothing else.</summary>
    /// <exception cref="FormatException">The bytes are something else.</exception>
    public static void Check(ReadOnlySpan<byte> vector)
    {
        // libSQL marks the other types with one more byte at the end.
        if (vector.Length % Size != 0)
        {
            throw new FormatException(
                $"vector: a BLOB of {vector.Length} bytes is not a vector of 32-bit numbers, the only type a SQLite file supports here");
        }
    }

    /// <summary>Reads a text such as <c>[1, 2.5, -3]</c>.</summary>
    /// <exception cref="FormatException">The text is not a vector.</exception>
    public static byte[] Parse(ReadOnlySpan<byte> text)
    {
        // libSQL ignores the spaces wherever they are.
        var compact = new byte[text.Length];
        var length = 0;
        foreach (var c in text)
        {
            if (c is not ((byte)' ' or (>= 9 and <= 13)))
            {
                compact[length++] = c;
            }
        }

        var rest = compact.AsSpan(0, length);
        if (rest is not [(byte)'[', ..])
        {
            throw new FormatException("vector: must start with '['");
        }

        var end = rest.IndexOf((byte)']');
        if (end < 0)
        {
            throw new FormatException("vector: must end with ']'");
        }

        if (end != rest.Length - 1)
        {
            throw new FormatException("vector: non-space symbols after closing ']' are forbidden");
        }

        rest = rest[1..end];
        if (rest.IsEmpty)
        {
            return [];
        }

        var vector = new byte[(rest.Count((byte)',') + 1) * Size];
        for (var i = 0; i < vector.Length / Size; i++)
        {
            var comma = rest.IndexOf((byte)',');
            var number = comma < 0 ? rest : rest[..comma];

            // The names of the special values are refused, as in libSQL. It rounds to a double first, and so does this.
            if (number.ContainsAnyExcept(NumberCharacters)
                || !double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            {
                throw new FormatException($"vector: invalid float at position {i}: '{Encoding.UTF8.GetString(number)}'");
            }

            BinaryPrimitives.WriteSingleLittleEndian(vector.AsSpan(i * Size), (float)value);
            rest = comma < 0 ? default : rest[(comma + 1)..];
        }

        return vector;
    }

    /// <summary>The text of a vector. Like libSQL, it keeps 6 digits of each value.</summary>
    public static string Format(ReadOnlySpan<byte> vector)
    {
        var text = new StringBuilder("[");
        for (var i = 0; i < vector.Length; i += Size)
        {
            if (i > 0)
            {
                text.Append(',');
            }

            var value = (double)BinaryPrimitives.ReadSingleLittleEndian(vector[i..]);
            text.Append(value switch
            {
                double.NaN => "NaN",
                double.PositiveInfinity => "Inf",
                double.NegativeInfinity => "-Inf",
                0 => "0", // also the negative one
                _ => value.ToString("g6", CultureInfo.InvariantCulture),
            });
        }

        return text.Append(']').ToString();
    }

    /// <summary>The cosine distance, from 0 to 2. Not a number, which SQLite reads as NULL, when a vector has only zeros.</summary>
    public static double Cosine(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
    {
        CheckLengths(left, right);
        float dot = 0, leftNorm = 0, rightNorm = 0;
        for (var i = 0; i < left.Length; i += Size)
        {
            var a = BinaryPrimitives.ReadSingleLittleEndian(left[i..]);
            var b = BinaryPrimitives.ReadSingleLittleEndian(right[i..]);
            dot += a * b;
            leftNorm += a * a;
            rightNorm += b * b;
        }

        return 1f - (dot / MathF.Sqrt(leftNorm * rightNorm));
    }

    /// <summary>The Euclidean distance.</summary>
    public static double Euclidean(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
    {
        CheckLengths(left, right);
        float sum = 0;
        for (var i = 0; i < left.Length; i += Size)
        {
            var difference = BinaryPrimitives.ReadSingleLittleEndian(left[i..]) - BinaryPrimitives.ReadSingleLittleEndian(right[i..]);
            sum += difference * difference;
        }

        return MathF.Sqrt(sum);
    }

    private static void CheckLengths(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
    {
        if (left.Length != right.Length)
        {
            throw new FormatException($"vector_distance: vectors must have the same length: {left.Length / Size} != {right.Length / Size}");
        }
    }
}
