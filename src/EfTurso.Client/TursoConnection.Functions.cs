namespace EfTurso.Client;

// Functions, aggregates and collations written in C# (#279). Only for a local file: the engine then runs in this process.
public sealed partial class TursoConnection
{
    // Kept while the connection is closed, because the native connection forgets them. In the order they were created: for
    // Turso Database the last one with a name wins.
    private readonly List<LocalFunction> _functions = [];
    private readonly List<(string Name, Comparison<string> Comparison)> _collations = [];

    /// <summary>
    /// Creates a function that SQL can call on this connection, in place of one with the same name and number of arguments. It
    /// stays when the connection is closed and opened again, and can be created before the connection is opened.
    /// </summary>
    /// <remarks>
    /// The arguments are converted as <see cref="TursoDataReader.GetFieldValue{T}"/> does, and the result is stored like the
    /// value of a parameter. A NULL needs a type that accepts <see langword="null"/>. What the function throws becomes the error
    /// of the statement, with the exception in <see cref="Exception.InnerException"/>. The function cannot use this connection.
    /// </remarks>
    /// <param name="name">The name in SQL. The case does not matter.</param>
    /// <param name="function">The function; <see langword="null"/> removes it.</param>
    /// <param name="isDeterministic">
    /// Whether the same arguments always give the same result. An index on an expression needs it, and the engine can then
    /// call the function fewer times.
    /// </param>
    /// <exception cref="NotSupportedException">The connection is to a server, which cannot call the code of the application.</exception>
    public void CreateFunction<TResult>(string name, Func<TResult>? function, bool isDeterministic = false)
        => AddFunction(name, 0, isDeterministic, function is null ? null : _ => function());

    /// <summary>Creates a function that takes any number of arguments, as the engine stores them.</summary>
    /// <inheritdoc cref="CreateFunction{TResult}(string, Func{TResult}, bool)"/>
    public void CreateFunction<TResult>(string name, Func<object?[], TResult>? function, bool isDeterministic = false)
        => AddFunction(name, -1, isDeterministic, function is null ? null : row => function(Values(row)));

    /// <inheritdoc cref="CreateFunction{TResult}(string, Func{TResult}, bool)"/>
    public void CreateFunction<T1, TResult>(string name, Func<T1, TResult>? function, bool isDeterministic = false)
        => AddFunction(
            name, 1, isDeterministic,
            function is null ? null : row => function(row.GetFieldValue<T1>(0)));

    /// <inheritdoc cref="CreateFunction{TResult}(string, Func{TResult}, bool)"/>
    public void CreateFunction<T1, T2, TResult>(string name, Func<T1, T2, TResult>? function, bool isDeterministic = false)
        => AddFunction(
            name, 2, isDeterministic,
            function is null ? null : row => function(row.GetFieldValue<T1>(0), row.GetFieldValue<T2>(1)));

    /// <inheritdoc cref="CreateFunction{TResult}(string, Func{TResult}, bool)"/>
    public void CreateFunction<T1, T2, T3, TResult>(string name, Func<T1, T2, T3, TResult>? function, bool isDeterministic = false)
        => AddFunction(
            name, 3, isDeterministic,
            function is null ? null : row => function(row.GetFieldValue<T1>(0), row.GetFieldValue<T2>(1), row.GetFieldValue<T3>(2)));

    /// <inheritdoc cref="CreateFunction{TResult}(string, Func{TResult}, bool)"/>
    public void CreateFunction<T1, T2, T3, T4, TResult>(string name, Func<T1, T2, T3, T4, TResult>? function, bool isDeterministic = false)
        => AddFunction(
            name, 4, isDeterministic,
            function is null ? null : row => function(row.GetFieldValue<T1>(0), row.GetFieldValue<T2>(1), row.GetFieldValue<T3>(2), row.GetFieldValue<T4>(3)));

    /// <inheritdoc cref="CreateFunction{TResult}(string, Func{TResult}, bool)"/>
    public void CreateFunction<T1, T2, T3, T4, T5, TResult>(string name, Func<T1, T2, T3, T4, T5, TResult>? function, bool isDeterministic = false)
        => AddFunction(
            name, 5, isDeterministic,
            function is null ? null : row => function(row.GetFieldValue<T1>(0), row.GetFieldValue<T2>(1), row.GetFieldValue<T3>(2), row.GetFieldValue<T4>(3), row.GetFieldValue<T5>(4)));

    /// <inheritdoc cref="CreateFunction{TResult}(string, Func{TResult}, bool)"/>
    public void CreateFunction<T1, T2, T3, T4, T5, T6, TResult>(string name, Func<T1, T2, T3, T4, T5, T6, TResult>? function, bool isDeterministic = false)
        => AddFunction(
            name, 6, isDeterministic,
            function is null ? null : row => function(row.GetFieldValue<T1>(0), row.GetFieldValue<T2>(1), row.GetFieldValue<T3>(2), row.GetFieldValue<T4>(3), row.GetFieldValue<T5>(4), row.GetFieldValue<T6>(5)));

    /// <inheritdoc cref="CreateFunction{TResult}(string, Func{TResult}, bool)"/>
    public void CreateFunction<T1, T2, T3, T4, T5, T6, T7, TResult>(string name, Func<T1, T2, T3, T4, T5, T6, T7, TResult>? function, bool isDeterministic = false)
        => AddFunction(
            name, 7, isDeterministic,
            function is null ? null : row => function(row.GetFieldValue<T1>(0), row.GetFieldValue<T2>(1), row.GetFieldValue<T3>(2), row.GetFieldValue<T4>(3), row.GetFieldValue<T5>(4), row.GetFieldValue<T6>(5), row.GetFieldValue<T7>(6)));

    /// <inheritdoc cref="CreateFunction{TResult}(string, Func{TResult}, bool)"/>
    public void CreateFunction<T1, T2, T3, T4, T5, T6, T7, T8, TResult>(string name, Func<T1, T2, T3, T4, T5, T6, T7, T8, TResult>? function, bool isDeterministic = false)
        => AddFunction(
            name, 8, isDeterministic,
            function is null ? null : row => function(row.GetFieldValue<T1>(0), row.GetFieldValue<T2>(1), row.GetFieldValue<T3>(2), row.GetFieldValue<T4>(3), row.GetFieldValue<T5>(4), row.GetFieldValue<T6>(5), row.GetFieldValue<T7>(6), row.GetFieldValue<T8>(7)));

    /// <summary>
    /// Creates a function that SQL can call on this connection for a group of rows, like <c>sum</c>, in place of one with the same
    /// name and number of arguments. It stays when the connection is closed and opened again.
    /// </summary>
    /// <remarks>See <see cref="CreateFunction{TResult}(string, Func{TResult}, bool)"/> for the values and the exceptions.</remarks>
    /// <param name="name">The name in SQL. The case does not matter.</param>
    /// <param name="seed">
    /// The value each group starts from, and the result of a group without rows. All the groups share it, so it must not be an
    /// object that <paramref name="function"/> changes, such as a list.
    /// </param>
    /// <param name="function">Gets the value so far and the arguments of a row, and returns the new value; <see langword="null"/> removes the aggregate.</param>
    /// <exception cref="NotSupportedException">The connection is to a server, which cannot call the code of the application.</exception>
    public void CreateAggregate<TAccumulate>(string name, TAccumulate seed, Func<TAccumulate, TAccumulate>? function)
        => CreateAggregate(name, seed, function, value => value);

    /// <inheritdoc cref="CreateAggregate{TAccumulate}(string, TAccumulate, Func{TAccumulate, TAccumulate})"/>
    /// <param name="name">The name in SQL. The case does not matter.</param>
    /// <param name="seed">The value each group starts from. It must not be an object that <paramref name="function"/> changes.</param>
    /// <param name="function">Gets the value so far and the arguments of a row, and returns the new value; <see langword="null"/> removes the aggregate.</param>
    /// <param name="resultSelector">Makes the result from the last value, or from the seed for a group without rows.</param>
    public void CreateAggregate<TAccumulate, TResult>(
        string name, TAccumulate seed, Func<TAccumulate, TAccumulate>? function, Func<TAccumulate, TResult> resultSelector)
        => AddAggregate(name, 0, seed, function is null ? null : (value, _) => function(value), resultSelector);

    /// <summary>Creates an aggregate that takes any number of arguments, as the engine stores them.</summary>
    /// <inheritdoc cref="CreateAggregate{TAccumulate}(string, TAccumulate, Func{TAccumulate, TAccumulate})"/>
    public void CreateAggregate<TAccumulate>(string name, TAccumulate seed, Func<TAccumulate, object?[], TAccumulate>? function)
        => CreateAggregate(name, seed, function, value => value);

    /// <summary>Creates an aggregate that takes any number of arguments, as the engine stores them.</summary>
    /// <inheritdoc cref="CreateAggregate{TAccumulate, TResult}(string, TAccumulate, Func{TAccumulate, TAccumulate}, Func{TAccumulate, TResult})"/>
    public void CreateAggregate<TAccumulate, TResult>(
        string name, TAccumulate seed, Func<TAccumulate, object?[], TAccumulate>? function, Func<TAccumulate, TResult> resultSelector)
        => AddAggregate(name, -1, seed, function is null ? null : (value, row) => function(value, Values(row)), resultSelector);

    /// <inheritdoc cref="CreateAggregate{TAccumulate}(string, TAccumulate, Func{TAccumulate, TAccumulate})"/>
    public void CreateAggregate<T1, TAccumulate>(string name, TAccumulate seed, Func<TAccumulate, T1, TAccumulate>? function)
        => CreateAggregate(name, seed, function, value => value);

    /// <inheritdoc cref="CreateAggregate{TAccumulate, TResult}(string, TAccumulate, Func{TAccumulate, TAccumulate}, Func{TAccumulate, TResult})"/>
    public void CreateAggregate<T1, TAccumulate, TResult>(
        string name, TAccumulate seed, Func<TAccumulate, T1, TAccumulate>? function, Func<TAccumulate, TResult> resultSelector)
        => AddAggregate(
            name, 1, seed,
            function is null ? null : (value, row) => function(value, row.GetFieldValue<T1>(0)),
            resultSelector);

    /// <inheritdoc cref="CreateAggregate{TAccumulate}(string, TAccumulate, Func{TAccumulate, TAccumulate})"/>
    public void CreateAggregate<T1, T2, TAccumulate>(string name, TAccumulate seed, Func<TAccumulate, T1, T2, TAccumulate>? function)
        => CreateAggregate(name, seed, function, value => value);

    /// <inheritdoc cref="CreateAggregate{TAccumulate, TResult}(string, TAccumulate, Func{TAccumulate, TAccumulate}, Func{TAccumulate, TResult})"/>
    public void CreateAggregate<T1, T2, TAccumulate, TResult>(
        string name, TAccumulate seed, Func<TAccumulate, T1, T2, TAccumulate>? function, Func<TAccumulate, TResult> resultSelector)
        => AddAggregate(
            name, 2, seed,
            function is null ? null : (value, row) => function(value, row.GetFieldValue<T1>(0), row.GetFieldValue<T2>(1)),
            resultSelector);

    /// <inheritdoc cref="CreateAggregate{TAccumulate}(string, TAccumulate, Func{TAccumulate, TAccumulate})"/>
    public void CreateAggregate<T1, T2, T3, TAccumulate>(string name, TAccumulate seed, Func<TAccumulate, T1, T2, T3, TAccumulate>? function)
        => CreateAggregate(name, seed, function, value => value);

    /// <inheritdoc cref="CreateAggregate{TAccumulate, TResult}(string, TAccumulate, Func{TAccumulate, TAccumulate}, Func{TAccumulate, TResult})"/>
    public void CreateAggregate<T1, T2, T3, TAccumulate, TResult>(
        string name, TAccumulate seed, Func<TAccumulate, T1, T2, T3, TAccumulate>? function, Func<TAccumulate, TResult> resultSelector)
        => AddAggregate(
            name, 3, seed,
            function is null ? null : (value, row) => function(value, row.GetFieldValue<T1>(0), row.GetFieldValue<T2>(1), row.GetFieldValue<T3>(2)),
            resultSelector);

    /// <inheritdoc cref="CreateAggregate{TAccumulate}(string, TAccumulate, Func{TAccumulate, TAccumulate})"/>
    public void CreateAggregate<T1, T2, T3, T4, TAccumulate>(string name, TAccumulate seed, Func<TAccumulate, T1, T2, T3, T4, TAccumulate>? function)
        => CreateAggregate(name, seed, function, value => value);

    /// <inheritdoc cref="CreateAggregate{TAccumulate, TResult}(string, TAccumulate, Func{TAccumulate, TAccumulate}, Func{TAccumulate, TResult})"/>
    public void CreateAggregate<T1, T2, T3, T4, TAccumulate, TResult>(
        string name, TAccumulate seed, Func<TAccumulate, T1, T2, T3, T4, TAccumulate>? function, Func<TAccumulate, TResult> resultSelector)
        => AddAggregate(
            name, 4, seed,
            function is null ? null : (value, row) => function(value, row.GetFieldValue<T1>(0), row.GetFieldValue<T2>(1), row.GetFieldValue<T3>(2), row.GetFieldValue<T4>(3)),
            resultSelector);

    /// <summary>
    /// Creates an order for texts, which SQL uses with <c>COLLATE</c> on this connection. It stays when the connection is closed and
    /// opened again.
    /// </summary>
    /// <remarks>
    /// It must always give the same order: SQLite keeps an index sorted with it. If it throws, the statement fails, and a
    /// transaction that is open is rolled back. Turso Database accepts it in queries, not in a table or an index.
    /// </remarks>
    /// <param name="name">The name in SQL. The case does not matter.</param>
    /// <param name="comparison">Compares two texts, as <see cref="string.Compare(string, string)"/> does; <see langword="null"/> removes the collation.</param>
    /// <exception cref="NotSupportedException">The connection is to a server, which cannot call the code of the application.</exception>
    public void CreateCollation(string name, Comparison<string>? comparison)
    {
        CheckName(name);
        var index = _collations.FindIndex(c => LocalClient.IsSame(c.Name, name));
        if (comparison is not null)
        {
            LocalClientIfOpen?.CreateCollation(name, comparison);
        }
        else if (index >= 0)
        {
            LocalClientIfOpen?.RemoveCollation(name);
        }

        if (index >= 0)
        {
            _collations.RemoveAt(index);
        }

        if (comparison is not null)
        {
            _collations.Add((name, comparison));
        }
    }

    private void AddFunction(string name, int argumentCount, bool isDeterministic, Func<TursoDataReader, object?>? function)
        => Add(name, argumentCount, function is null ? null : new LocalFunction(name, argumentCount, isDeterministic) { Scalar = function });

    private void AddAggregate<TAccumulate, TResult>(
        string name, int argumentCount, TAccumulate seed, Func<TAccumulate, TursoDataReader, TAccumulate>? step, Func<TAccumulate, TResult> result)
    {
        ArgumentNullException.ThrowIfNull(result);
        Add(
            name,
            argumentCount,
            step is null
                ? null
                : new LocalFunction(name, argumentCount, false)
                {
                    Seed = seed,
                    Step = (value, row) => step((TAccumulate)value!, row),
                    Result = value => result((TAccumulate)value!),
                });
    }

    private void Add(string name, int argumentCount, LocalFunction? function)
    {
        CheckName(name);
        var index = _functions.FindIndex(f => LocalClient.IsSame(f.Name, name) && f.ArgumentCount == argumentCount);
        if (function is not null)
        {
            LocalClientIfOpen?.CreateFunction(function, Formats);
        }
        else if (index >= 0)
        {
            LocalClientIfOpen?.RemoveFunction(name, argumentCount);
        }

        if (index >= 0)
        {
            _functions.RemoveAt(index);
        }

        if (function is not null)
        {
            _functions.Add(function);
        }
    }

    private void CheckName(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (name.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException("The name contains a zero character.", nameof(name));
        }

        // A closed connection without an address is checked when it is opened.
        if (_client is HranaHttpClient || !string.IsNullOrEmpty(TryParse()?.Server))
        {
            throw NotOnServer();
        }
    }

    private void ThrowIfServerHasFunctions()
    {
        if (_functions.Count > 0 || _collations.Count > 0)
        {
            throw NotOnServer();
        }
    }

    private static NotSupportedException NotOnServer()
        => new(
            "Functions, aggregates and collations written in C# work only on a local file ('Data Source=app.db'). "
            + "This connection is to a server, which cannot call the code of the application.");

    private LocalClient? LocalClientIfOpen => _client as LocalClient;

    private void RegisterAll(LocalClient client)
    {
        foreach (var function in _functions)
        {
            client.CreateFunction(function, Formats);
        }

        foreach (var (name, comparison) in _collations)
        {
            client.CreateCollation(name, comparison);
        }
    }

    private static object?[] Values(TursoDataReader row)
    {
        var values = new object?[row.FieldCount];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = row.IsDBNull(i) ? null : row.GetValue(i);
        }

        return values;
    }
}
