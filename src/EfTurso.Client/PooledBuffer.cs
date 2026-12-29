using System.Buffers;

namespace EfTurso.Client;

/// <summary>
/// A growing buffer of bytes from <see cref="ArrayPool{T}"/>, for the body of a request or of an answer. The pool is
/// shared with the whole application and the bodies hold data of the database, so the bytes used are erased before an
/// array goes back. Nothing taken from the buffer may be used after <see cref="Dispose"/>, or after more is written.
/// </summary>
internal sealed class PooledBuffer : IBufferWriter<byte>, IDisposable
{
    private const int InitialSize = 16 * 1024;

    private byte[]? _array = ArrayPool<byte>.Shared.Rent(InitialSize);

    /// <summary>How many bytes have been written.</summary>
    public int Length { get; private set; }

    public ReadOnlyMemory<byte> Written => Array.AsMemory(0, Length);

    private byte[] Array
    {
        get
        {
            ObjectDisposedException.ThrowIf(_array is null, this);
            return _array;
        }
    }

    /// <summary>The free space, never empty and at least <paramref name="sizeHint"/> bytes.</summary>
    public Memory<byte> GetMemory(int sizeHint = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sizeHint);
        var needed = Math.Max(sizeHint, 1);
        if (Array.Length - Length < needed)
        {
            Grow(needed);
        }

        return Array.AsMemory(Length);
    }

    public Span<byte> GetSpan(int sizeHint = 0) => GetMemory(sizeHint).Span;

    public void Advance(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, Array.Length - Length);
        Length += count;
    }

    /// <summary>Drops the first bytes, which have been used, and moves the others to the start.</summary>
    public void RemoveHead(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, Length);
        if (count == 0)
        {
            return;
        }

        var left = Length - count;
        Array.AsSpan(count, left).CopyTo(Array);
        Array.AsSpan(left, count).Clear(); // Dispose erases only up to Length
        Length = left;
    }

    private void Grow(int needed)
    {
        var old = Array;
        if ((long)Length + needed > System.Array.MaxLength)
        {
            throw new HranaException("The body of the request or of the response is larger than an array can hold.");
        }

        var larger = ArrayPool<byte>.Shared.Rent((int)Math.Clamp(old.Length * 2L, Length + needed, System.Array.MaxLength));
        old.AsSpan(0, Length).CopyTo(larger);
        _array = larger;
        Return(old, Length);
    }

    private static void Return(byte[] array, int used)
    {
        array.AsSpan(0, used).Clear();
        ArrayPool<byte>.Shared.Return(array);
    }

    public void Dispose()
    {
        // Returning an array twice would give it to two users at the same time.
        if (Interlocked.Exchange(ref _array, null) is { } array)
        {
            Return(array, Length);
        }
    }
}
