using System.Runtime.InteropServices;

namespace EfTurso.Client;

/// <summary>
/// A function of the application, registered with <c>CreateFunction</c> or <c>CreateAggregate</c>. The arguments of a call are
/// the only row of a reader, so they are converted as the columns of a query are.
/// </summary>
/// <param name="Name">The name in SQL.</param>
/// <param name="ArgumentCount">How many arguments it takes; -1 for any number.</param>
/// <param name="IsDeterministic">Whether the same arguments always give the same result.</param>
internal sealed record LocalFunction(string Name, int ArgumentCount, bool IsDeterministic)
{
    /// <summary>The body of a scalar function; <see langword="null"/> for an aggregate.</summary>
    public Func<TursoDataReader, object?>? Scalar { get; init; }

    /// <summary>The value an aggregate starts from, for each group.</summary>
    public object? Seed { get; init; }

    public Func<object?, TursoDataReader, object?>? Step { get; init; }

    public Func<object?, object?>? Result { get; init; }
}

/// <summary>
/// What a native library calls: a function or a collation of the application on one native connection. No exception leaves
/// these methods, because it would end the process: the client keeps it, and the statement fails with it.
/// </summary>
internal sealed class LocalCallback
{
    private const int NoAggregate = 0;

    private readonly LocalClient _client;
    private readonly TursoFormats _formats;
    private readonly LocalFunction? _function;
    private readonly Comparison<string>? _comparison;

    // Weak, or a connection that nobody closed would never be collected. The client keeps this object alive.
    private GCHandle _handle;

    public LocalCallback(LocalClient client, LocalFunction function, TursoFormats formats)
        : this(client, formats)
        => _function = function;

    public LocalCallback(LocalClient client, Comparison<string> comparison)
        : this(client, TursoFormats.Default)
        => _comparison = comparison;

    private LocalCallback(LocalClient client, TursoFormats formats)
    {
        _client = client;
        _formats = formats;
        _handle = GCHandle.Alloc(this, GCHandleType.Weak);
    }

    ~LocalCallback() => _handle.Free();

    /// <summary>What the native library passes back to its callbacks.</summary>
    public nint Context => GCHandle.ToIntPtr(_handle);

    public static LocalCallback From(nint context)
        => GCHandle.FromIntPtr(context).Target as LocalCallback
            ?? throw new InvalidOperationException("The connection of this function is closed.");

    /// <summary>Calls a scalar function.</summary>
    /// <returns>The message of the error; <see langword="null"/> when the call succeeded.</returns>
    public string? Call(object?[] arguments, out HranaValue result)
        => Run(() => _function!.Scalar!(Read(arguments)), out result);

    /// <summary>Starts a group of an aggregate.</summary>
    /// <returns>The number of the group, never zero.</returns>
    public nint BeginAggregate() => _client.AddAggregate(_function!.Seed);

    /// <summary>Adds a row to a group.</summary>
    /// <returns>As <see cref="Call"/>.</returns>
    public string? Step(nint aggregate, object?[] arguments)
        => Run(
            () =>
            {
                _client.Aggregates[aggregate] = _function!.Step!(_client.Aggregates[aggregate], Read(arguments));
                return null;
            },
            out _);

    /// <summary>The result of a group. Zero is a group without rows.</summary>
    /// <returns>As <see cref="Call"/>.</returns>
    public string? Finish(nint aggregate, out HranaValue result)
        => Run(
            () => _function!.Result!(aggregate != NoAggregate && _client.Aggregates.Remove(aggregate, out var state) ? state : _function.Seed),
            out result);

    /// <summary>Compares two texts. The engines do not let a collation fail, so the client reports the error when the statement ends.</summary>
    public int Compare(string left, string right)
    {
        var order = 0;
        var error = Run(
            () =>
            {
                order = _comparison!(left, right);
                return null;
            },
            out _);
        return error is null ? order : string.CompareOrdinal(left, right);
    }

    private TursoDataReader Read(object?[] arguments)
    {
        var names = new string[arguments.Length];
        for (var i = 0; i < names.Length; i++)
        {
            names[i] = $"argument {i + 1}";
        }

        var reader = new TursoDataReader(names, null, [arguments], formats: _formats);
        reader.Read();
        return reader;
    }

    private string? Run(Func<object?> work, out HranaValue result)
    {
        result = HranaValue.Null;

        // The statement has failed already: SQLite still asks an aggregate for its result, and a sort goes on comparing.
        if (_client.CallbackError is { } earlier)
        {
            return earlier.Message;
        }

        _client.InCallback = true;
        try
        {
            result = TursoValueBinder.Bind(work(), _formats);
            return null;
        }
#pragma warning disable CA1031 // It becomes the error of the statement.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _client.CallbackError = ex;
            return ex.Message;
        }
        finally
        {
            _client.InCallback = false;
        }
    }
}
