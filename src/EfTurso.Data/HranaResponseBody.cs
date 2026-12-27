using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Unicode;

namespace EfTurso.Data;

/// <summary>
/// The body of one server answer: its bytes in a pooled buffer and the JSON document parsed from them, once. The
/// document reads from the buffer, so neither may be used after <see cref="Dispose"/>: everything a caller keeps
/// (rows, texts, messages) has to be copied out before. If it is not disposed, after an error for example, the buffer
/// is simply not reused.
/// </summary>
internal sealed class HranaResponseBody : IDisposable
{
    private const int InitialSize = 16 * 1024;

    private byte[]? _buffer = ArrayPool<byte>.Shared.Rent(InitialSize);
    private JsonDocument? _document;

    /// <summary>How many bytes of the body have been read.</summary>
    public int Length { get; private set; }

    /// <summary>The space for the next read; never empty. The caller reports what it read with <see cref="Advance"/>.</summary>
    public Memory<byte> GetFreeSpace()
    {
        if (Length == Bytes.Length)
        {
            Grow();
        }

        return Bytes.AsMemory(Length);
    }

    public void Advance(int count) => Length += count;

    /// <summary>The body as text, for the errors that report it.</summary>
    public string Text => Encoding.UTF8.GetString(Bytes, 0, Length);

    /// <summary>Parses the body. To be called once; <see cref="Root"/> is available afterwards.</summary>
    /// <exception cref="JsonException">The body is not valid JSON.</exception>
    public JsonElement Parse()
    {
        // The JSON reader does not check that the texts are valid UTF-8 and fails later, when one is read. Decoding
        // replaces the invalid bytes with U+FFFD, so the value is readable. No known server sends such a body.
        ReadOnlyMemory<byte> utf8 = Utf8.IsValid(Bytes.AsSpan(0, Length))
            ? Bytes.AsMemory(0, Length)
            : Encoding.UTF8.GetBytes(Text);
        _document = JsonDocument.Parse(utf8);
        return _document.RootElement;
    }

    public JsonElement Root => (_document ?? throw new InvalidOperationException("The body has not been parsed.")).RootElement;

    private byte[] Bytes
    {
        get
        {
            ObjectDisposedException.ThrowIf(_buffer is null, this);
            return _buffer;
        }
    }

    private void Grow()
    {
        var old = Bytes;
        if (old.Length >= Array.MaxLength)
        {
            throw new HranaException("The server response is larger than an array can hold.");
        }

        var larger = ArrayPool<byte>.Shared.Rent((int)Math.Min(old.Length * 2L, Array.MaxLength));
        old.AsSpan(0, Length).CopyTo(larger);
        _buffer = larger;
        Return(old, Length);
    }

    // The pool is shared with the whole application and the body holds data of the database: it is erased first.
    private static void Return(byte[] buffer, int used)
    {
        buffer.AsSpan(0, used).Clear();
        ArrayPool<byte>.Shared.Return(buffer);
    }

    public void Dispose()
    {
        _document?.Dispose();
        _document = null;

        // Returning a buffer twice would give it to two users at the same time.
        if (Interlocked.Exchange(ref _buffer, null) is { } buffer)
        {
            Return(buffer, Length);
        }
    }
}
