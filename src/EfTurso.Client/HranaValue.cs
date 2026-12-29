using System.Globalization;
using System.Text.Json;

namespace EfTurso.Client;

/// <summary>
/// A value sent to the server, in one of the five types of the Hrana protocol. The default value is NULL. A blob is not
/// copied: the array is read when the request is written.
/// </summary>
internal readonly struct HranaValue
{
    internal enum Kind : byte
    {
        Null,
        Integer,
        Float,
        Text,
        Blob,
    }

    private readonly Kind _kind;
    private readonly long _bits; // an integer, or the bits of a float
    private readonly object? _reference; // the string of a text, the byte[] of a blob

    private HranaValue(Kind kind, long bits, object? reference)
    {
        _kind = kind;
        _bits = bits;
        _reference = reference;
    }

    // For an engine inside the process, which binds the value instead of writing it as JSON.
    internal Kind Type => _kind;

    internal long AsInteger => _bits;

    internal double AsFloat => BitConverter.Int64BitsToDouble(_bits);

    internal string AsText => (string)_reference!;

    internal byte[] AsBlob => (byte[])_reference!;

    public static HranaValue Null => default;

    public static HranaValue Integer(long value) => new(Kind.Integer, value, null);

    /// <summary>
    /// A float, or NULL for NaN and the infinities: they have no JSON representation, and NULL is what SQLite itself
    /// stores for NaN.
    /// </summary>
    public static HranaValue Float(double value)
        => double.IsFinite(value) ? new(Kind.Float, BitConverter.DoubleToInt64Bits(value), null) : Null;

    public static HranaValue Text(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new(Kind.Text, 0, value);
    }

    public static HranaValue Blob(byte[] value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new(Kind.Blob, 0, value);
    }

    /// <summary>Writes the value as a Hrana object, for example <c>{"type":"integer","value":"42"}</c>.</summary>
    public void WriteTo(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        switch (_kind)
        {
            case Kind.Integer:
                // As a string: a JSON number loses precision beyond 2^53 in some readers, and the protocol asks for it.
                Span<byte> digits = stackalloc byte[20]; // "-9223372036854775808"
                _bits.TryFormat(digits, out var length, default, CultureInfo.InvariantCulture);
                writer.WriteString("type"u8, "integer"u8);
                writer.WriteString("value"u8, digits[..length]);
                break;

            case Kind.Float:
                writer.WriteString("type"u8, "float"u8);
                writer.WriteNumber("value"u8, BitConverter.Int64BitsToDouble(_bits));
                break;

            case Kind.Text:
                writer.WriteString("type"u8, "text"u8);
                writer.WriteString("value"u8, (string)_reference!);
                break;

            case Kind.Blob:
                writer.WriteString("type"u8, "blob"u8);
                writer.WriteBase64String("base64"u8, (byte[])_reference!);
                break;

            default:
                writer.WriteString("type"u8, "null"u8);
                break;
        }

        writer.WriteEndObject();
    }
}
