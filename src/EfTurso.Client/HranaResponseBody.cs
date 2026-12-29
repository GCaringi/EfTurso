using System.Text;
using System.Text.Json;
using System.Text.Unicode;

namespace EfTurso.Client;

/// <summary>
/// The body of one server answer: its bytes in a pooled buffer and the JSON document parsed from them, once. The
/// document reads from the buffer, so neither may be used after <see cref="Dispose"/>: everything a caller keeps
/// (rows, texts, messages) has to be copied out before. If it is not disposed, after an error for example, the buffer
/// is simply not reused.
/// </summary>
internal sealed class HranaResponseBody : IDisposable
{
    private readonly PooledBuffer _buffer = new();
    private JsonDocument? _document;

    /// <summary>How many bytes of the body have been read.</summary>
    public int Length => _buffer.Length;

    /// <summary>The space for the next read; never empty. The caller reports what it read with <see cref="Advance"/>.</summary>
    public Memory<byte> GetFreeSpace() => _buffer.GetMemory();

    public void Advance(int count) => _buffer.Advance(count);

    /// <summary>The body as text, for the errors that report it.</summary>
    public string Text => Encoding.UTF8.GetString(_buffer.Written.Span);

    /// <summary>Parses the body. To be called once; <see cref="Root"/> is available afterwards.</summary>
    /// <exception cref="JsonException">The body is not valid JSON.</exception>
    public JsonElement Parse()
    {
        _document = JsonDocument.Parse(ValidUtf8(_buffer.Written));
        return _document.RootElement;
    }

    // The JSON reader does not check that the texts are valid UTF-8 and fails later, when one is read. Decoding
    // replaces the invalid bytes with U+FFFD, so the value is readable. No known server sends such a body.
    internal static ReadOnlyMemory<byte> ValidUtf8(ReadOnlyMemory<byte> json)
        => Utf8.IsValid(json.Span) ? json : Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(json.Span));

    public JsonElement Root => (_document ?? throw new InvalidOperationException("The body has not been parsed.")).RootElement;

    public void Dispose()
    {
        _document?.Dispose();
        _document = null;
        _buffer.Dispose();
    }
}
