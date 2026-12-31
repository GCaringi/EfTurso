using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace EfTurso.Client;

/// <summary>
/// ADO.NET command for Turso/libSQL.
/// </summary>
public sealed class TursoCommand : DbCommand
{
    private readonly TursoParameterCollection _parameters = new();
    private TursoConnection? _connection;
    private TursoTransaction? _transaction;

    /// <summary>Creates an empty command.</summary>
    public TursoCommand()
    {
    }

    /// <summary>Creates a command with its SQL and, if given, its connection and transaction.</summary>
    public TursoCommand(string? commandText, TursoConnection? connection = null, TursoTransaction? transaction = null)
    {
        CommandText = commandText;
        Connection = connection;
        Transaction = transaction;
    }

    private string? _commandText;

    // ADO.NET declares CommandText as non-nullable for reads and [AllowNull] for writes: an unset command
    // reads as an empty string, which ExecuteCore rejects with a clear message.
    [AllowNull]
    public override string CommandText
    {
        get => _commandText ?? string.Empty;
        set => _commandText = value;
    }

    /// <summary>The default <see cref="CommandTimeout" />, in seconds: what the fixed HTTP timeout used to be.</summary>
    public const int DefaultCommandTimeout = 100;

    // Null until it is set: the connection string then decides.
    private int? _commandTimeout;

    /// <summary>
    /// How long, in seconds, one execution may take before it is abandoned with a <see cref="TimeoutException" />.
    /// 0 means no limit, as in the other ADO.NET providers. Without a value of its own the command has the
    /// <c>Default Timeout</c> of the connection string, or <see cref="DefaultCommandTimeout" />.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public override int CommandTimeout
    {
        get => _commandTimeout ?? Connection?.DefaultTimeout ?? DefaultCommandTimeout;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _commandTimeout = value;
        }
    }

    private TimeSpan Timeout
        => CommandTimeout is > 0 and var seconds ? TimeSpan.FromSeconds(seconds) : System.Threading.Timeout.InfiniteTimeSpan;

    private CommandType _commandType = CommandType.Text;

    /// <summary>
    /// Only <see cref="System.Data.CommandType.Text" /> is supported: Hrana has no stored procedures and no
    /// <c>TableDirect</c>, so any other value is rejected instead of being accepted and ignored.
    /// </summary>
    /// <exception cref="ArgumentException">The value is not <see cref="System.Data.CommandType.Text" />.</exception>
    public override CommandType CommandType
    {
        get => _commandType;
        set
        {
            if (value != CommandType.Text)
            {
                throw new ArgumentException(
                    $"CommandType.{value} is not supported by Turso; only CommandType.Text is.", nameof(value));
            }

            _commandType = value;
        }
    }

    public override bool DesignTimeVisible { get; set; }

    public override UpdateRowSource UpdatedRowSource { get; set; }

    /// <summary>The connection of the command. Only a <see cref="TursoConnection" /> can be assigned.</summary>
    /// <exception cref="ArgumentException">The value is a connection of another provider.</exception>
    protected override DbConnection? DbConnection
    {
        get => _connection;
        set => _connection = value switch
        {
            null => null,
            TursoConnection connection => connection,
            _ => throw new ArgumentException(
                $"A Turso command needs a {nameof(TursoConnection)}, not a {value.GetType().Name}.", nameof(value)),
        };
    }

    /// <summary>The parameters of the command.</summary>
    public new TursoParameterCollection Parameters => _parameters;

    protected override DbParameterCollection DbParameterCollection => _parameters;

    /// <summary>
    /// The transaction the command runs in. As with SqlClient and Microsoft.Data.Sqlite, a command on a
    /// connection that has a pending transaction must have that transaction assigned, and a command
    /// whose transaction is not the connection's current one is rejected when it executes.
    /// </summary>
    public new TursoTransaction? Transaction
    {
        get => _transaction;
        set => _transaction = value;
    }

    /// <inheritdoc cref="Transaction" />
    /// <exception cref="ArgumentException">The value is a transaction of another provider.</exception>
    protected override DbTransaction? DbTransaction
    {
        get => _transaction;
        set => _transaction = value switch
        {
            null => null,
            TursoTransaction transaction => transaction,
            _ => throw new ArgumentException(
                $"A Turso command needs a {nameof(TursoTransaction)}, not a {value.GetType().Name}.", nameof(value)),
        };
    }

    public new TursoConnection? Connection
    {
        get => _connection;
        set => _connection = value;
    }

    // The cancellation source of the execution in progress, if any. Cancel() fires it from another thread.
    private CancellationTokenSource? _execution;

    /// <summary>
    /// Cancels the execution in progress on another thread: it ends with an <see cref="OperationCanceledException" />.
    /// Does nothing when the command is idle. Hrana over HTTP cannot interrupt a statement the server is already
    /// running; the client stops waiting for it (the server finishes or aborts it on its own).
    /// </summary>
    public override void Cancel()
    {
        try
        {
            Volatile.Read(ref _execution)?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The execution finished in the meantime: nothing left to cancel.
        }
    }

    /// <summary>
    /// Runs the command and returns the number of rows it changed. A text with several statements (a script) works too,
    /// if the command has no parameters: it stops at the first failure and, outside a transaction, what ran before stays
    /// saved.
    /// </summary>
    /// <returns>The number of rows changed; -1 for a script, because the server does not report it.</returns>
    public override int ExecuteNonQuery()
    {
        var sql = CommandText;
        var started = Stopwatch.GetTimestamp();
        return Execute((client, args, token) =>
        {
            try
            {
                return ToInt32(client.ExecuteStmt(sql, null, args, wantRows: false, Timeout, token).AffectedRowCount);
            }
            catch (TursoException ex) when (IsScript(ex, args))
            {
                client.ExecuteSequence(sql, TimeoutLeft(started), token);
                return -1;
            }
        });
    }

    // The server refuses several statements in one execute request before it runs any of them, so the text can be sent
    // again as a sequence. Asking the server is the only way that never gets it wrong: a semicolon can be in a string, in
    // a comment or in the body of a trigger. A sequence has no parameters, so with them the error stays.
    private static bool IsScript(TursoException ex, List<NamedArg> args)
        => ex.SqliteCode == "SQL_MANY_STATEMENTS" && args.Count == 0;

    // CommandTimeout limits the execution, not each of its requests.
    private TimeSpan TimeoutLeft(long started)
    {
        var limit = Timeout;
        if (limit == System.Threading.Timeout.InfiniteTimeSpan)
        {
            return limit;
        }

        var left = limit - Stopwatch.GetElapsedTime(started);
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    public override object? ExecuteScalar()
        => FirstValue(ExecuteCore(wantRows: true));

    // ADO.NET contract (SqlClient, Microsoft.Data.Sqlite): null when there is no row, DBNull.Value when the
    // first column of the first row is NULL.
    private static object? FirstValue(HranaExecuteResult result)
        => result.Rows.Count == 0 || result.Columns.Count == 0 ? null : result.Rows[0][0];

    // The affected row count is a 64-bit number on the wire but ExecuteNonQuery returns an int: clamp
    // instead of throwing OverflowException after the statement already ran.
    internal static int ToInt32(long affectedRows)
        => (int)Math.Clamp(affectedRows, 0, int.MaxValue);

    public override void Prepare()
    {
        // Hrana does not support prepared statements explicitly — statements are sent as text
    }

    /// <summary>Creates a parameter. It has to be added to <see cref="Parameters" />.</summary>
#pragma warning disable CA1822 // It hides an instance member of DbCommand.
    public new TursoParameter CreateParameter() => new();
#pragma warning restore CA1822

    protected override DbParameter CreateDbParameter() => CreateParameter();

    /// <summary>
    /// Lets <c>ExecuteReader</c> run a text with several statements, in one request and stopping at the first failure,
    /// like a <see cref="TursoBatch"/>; the reader has one result set per statement that returns columns. Set by the
    /// EF Core provider for the batches of <c>SaveChanges</c> (#143). Without it the server rejects such a text.
    /// </summary>
    internal bool SplitStatements { get; set; }

    /// <summary>
    /// Makes <c>ExecuteReader</c> run the statements of the text in a transaction of their own, all in one request (#275).
    /// One value for each statement: whether it must change exactly one row. If one does not, nothing is saved and the
    /// reader has <see cref="TursoDataReader.RowCheckFailed"/>. Only for a server. Set by the EF Core provider.
    /// </summary>
    internal IReadOnlyList<bool>? RowChecks { get; set; }

    private TursoDataReader ToReader(IReadOnlyList<HranaExecuteResult>? atomicResults, CommandBehavior behavior)
        => atomicResults is null ? TursoDataReader.ForFailedRowCheck() : TursoBatch.ToReader(atomicResults, Connection, behavior);

    // The statements of the text when it has to be split and has more than one, otherwise null.
    private List<SqlStatement>? SeveralStatements()
        => SplitStatements && SqlStatementSplitter.Split(CommandText) is { Count: > 1 } statements ? statements : null;

    // Each statement gets only the parameters it uses: sending all of them with every one would make the size of the
    // request grow with the square of the number of statements.
    private static List<HranaBatchStatement> Bind(List<SqlStatement> statements, List<NamedArg> namedArgs)
    {
        var byName = new Dictionary<string, NamedArg>(namedArgs.Count, StringComparer.Ordinal);
        foreach (var arg in namedArgs)
        {
            byName.TryAdd(arg.Name, arg);
        }

        return statements.ConvertAll(statement =>
        {
            var used = new List<NamedArg>(statement.ParameterNames.Count);
            foreach (var name in statement.ParameterNames)
            {
                if (byName.TryGetValue(name, out var arg))
                {
                    used.Add(arg);
                }
            }

            return new HranaBatchStatement(statement.Text, null, used, WantRows: true);
        });
    }

    /// <summary>Runs the command and returns its rows.</summary>
    public new TursoDataReader ExecuteReader() => ExecuteReader(CommandBehavior.Default);

    /// <summary>
    /// Runs the command and returns its rows. With <see cref="CommandBehavior.SchemaOnly"/> the statement is not run: the
    /// server only parses it, and the reader has the columns and no rows.
    /// </summary>
    public new TursoDataReader ExecuteReader(CommandBehavior behavior)
    {
        if ((behavior & CommandBehavior.SchemaOnly) != 0)
        {
            return ToReader(Execute((client, _, token) => client.Describe(CommandText, Timeout, token)), behavior);
        }

        if (RowChecks is { } checks)
        {
            return ToReader(
                Execute((client, args, token) => ((HranaHttpClient)client).ExecuteAtomic(
                    Bind(SqlStatementSplitter.Split(CommandText), args), checks, Timeout, token)),
                behavior);
        }

        if (SeveralStatements() is { } statements)
        {
            var results = Execute((client, args, token) => client.ExecuteChain(Bind(statements, args), Timeout, token));
            return TursoBatch.ToReader(results, Connection, behavior);
        }

        return OpenCursor(behavior) ?? ToReader(ExecuteCore(wantRows: true), behavior);
    }

    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => ExecuteReader(behavior);

    /// <inheritdoc cref="ExecuteReader()" />
    public new Task<TursoDataReader> ExecuteReaderAsync() => ExecuteReaderAsync(CommandBehavior.Default, CancellationToken.None);

    /// <inheritdoc cref="ExecuteReader()" />
    public new Task<TursoDataReader> ExecuteReaderAsync(CancellationToken cancellationToken)
        => ExecuteReaderAsync(CommandBehavior.Default, cancellationToken);

    /// <inheritdoc cref="ExecuteReader(CommandBehavior)" />
    public new Task<TursoDataReader> ExecuteReaderAsync(CommandBehavior behavior)
        => ExecuteReaderAsync(behavior, CancellationToken.None);

    protected override async Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken)
        => await ExecuteReaderAsync(behavior, cancellationToken).ConfigureAwait(false);

    /// <inheritdoc cref="ExecuteReader(CommandBehavior)" />
    public new async Task<TursoDataReader> ExecuteReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken)
    {
        if ((behavior & CommandBehavior.SchemaOnly) != 0)
        {
            return ToReader(
                await ExecuteAsync((client, _, token) => client.DescribeAsync(CommandText, Timeout, token), cancellationToken).ConfigureAwait(false),
                behavior);
        }

        if (RowChecks is { } checks)
        {
            return ToReader(
                await ExecuteAsync(
                    (client, args, token) => ((HranaHttpClient)client).ExecuteAtomicAsync(
                        Bind(SqlStatementSplitter.Split(CommandText), args), checks, Timeout, token),
                    cancellationToken).ConfigureAwait(false),
                behavior);
        }

        if (SeveralStatements() is { } statements)
        {
            var results = await ExecuteAsync(
                (client, args, token) => client.ExecuteChainAsync(Bind(statements, args), Timeout, token),
                cancellationToken).ConfigureAwait(false);
            return TursoBatch.ToReader(results, Connection, behavior);
        }

        return await OpenCursorAsync(behavior, cancellationToken).ConfigureAwait(false)
            ?? ToReader(await ExecuteCoreAsync(wantRows: true, cancellationToken).ConfigureAwait(false), behavior);
    }

    // Streaming=true (#145). Only for a query: a write must not depend on whether its rows are read to the end,
    // and a cursor does not turn the foreign keys on. And only outside a transaction, where a cursor would block the other
    // commands (sqld) or lose the transaction (Turso Cloud).
    private bool CanStream
        => Connection is { Streaming: true, CurrentTransaction: null } && !SqlStatementSplitter.NeedsForeignKeys(CommandText);

    // Null when the command cannot be streamed.
    private TursoDataReader? OpenCursor(CommandBehavior behavior)
    {
        if (!CanStream)
        {
            return null;
        }

        var (client, args) = PrepareExecution();
        var execution = StartCursorExecution();
        var cursor = client.OpenCursor(new HranaBatchStatement(CommandText, null, args, WantRows: true), Timeout, execution);
        return cursor is null ? null : new TursoDataReader(cursor, cursor.Read(), ConnectionToClose(behavior), Connection?.Formats);
    }

    private async Task<TursoDataReader?> OpenCursorAsync(CommandBehavior behavior, CancellationToken cancellationToken)
    {
        if (!CanStream)
        {
            return null;
        }

        var (client, args) = PrepareExecution();
        var execution = StartCursorExecution();
        var cursor = await client.OpenCursorAsync(
            new HranaBatchStatement(CommandText, null, args, WantRows: true), Timeout, execution, cancellationToken).ConfigureAwait(false);
        return cursor is null
            ? null
            : new TursoDataReader(
                cursor, await cursor.ReadAsync(cancellationToken).ConfigureAwait(false), ConnectionToClose(behavior), Connection?.Formats);
    }

    // Cancel() has to work while the rows are read too, so the source outlives this call. It has no timer: nothing to
    // dispose, and cancelling it after the end does nothing.
    private CancellationTokenSource StartCursorExecution()
    {
        var execution = new CancellationTokenSource();
        Volatile.Write(ref _execution, execution);
        return execution;
    }

    private TursoDataReader ToReader(HranaExecuteResult result, CommandBehavior behavior)
        => new(result.Columns, result.DeclaredTypes, result.Rows, ConnectionToClose(behavior), Connection?.Formats);

    /// <inheritdoc cref="ExecuteNonQuery" />
    public override Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken)
    {
        var sql = CommandText;
        var started = Stopwatch.GetTimestamp();
        return ExecuteAsync(
            async (client, args, token) =>
            {
                try
                {
                    var result = await client.ExecuteStmtAsync(sql, null, args, wantRows: false, Timeout, token).ConfigureAwait(false);
                    return ToInt32(result.AffectedRowCount);
                }
                catch (TursoException ex) when (IsScript(ex, args))
                {
                    await client.ExecuteSequenceAsync(sql, TimeoutLeft(started), token).ConfigureAwait(false);
                    return -1;
                }
            },
            cancellationToken);
    }

    public override async Task<object?> ExecuteScalarAsync(CancellationToken cancellationToken)
        => FirstValue(await ExecuteCoreAsync(wantRows: true, cancellationToken).ConfigureAwait(false));

    // CommandBehavior.CloseConnection: the reader closes the connection when it is closed. SchemaOnly
    // does not run the statement. The others are hints (SingleRow, SequentialAccess), and so is KeyInfo: the server does
    // not say which table a column comes from, so the reader cannot know the keys.
    private TursoConnection? ConnectionToClose(CommandBehavior behavior)
        => (behavior & CommandBehavior.CloseConnection) != 0 ? Connection : null;

    private void ValidateTransaction(TursoConnection connection)
        => ValidateTransaction(connection, _transaction);

    // Shared with TursoBatch: the transaction a command (or batch) names must be the connection's current one.
    internal static void ValidateTransaction(TursoConnection connection, DbTransaction? transaction)
    {
        var current = connection.CurrentTransaction;
        if (ReferenceEquals(transaction, current))
        {
            return;
        }

        if (transaction is null)
        {
            throw new InvalidOperationException(
                "Execute requires the command to have a transaction object when the connection assigned to the "
                + "command is in a pending local transaction. Set the Transaction property of the command.");
        }

        throw new InvalidOperationException(
            transaction is TursoTransaction { IsCompleted: true }
                ? "The transaction assigned to the command has already been committed or rolled back."
                : "The transaction assigned to the command is not the current transaction of its connection.");
    }

    // Everything both execution paths check before sending: an open connection, the right transaction, text and
    // bindable parameters. Throws before any request is made.
    private (ITursoClient Client, List<NamedArg> NamedArgs) PrepareExecution()
    {
        var connection = Connection ?? throw new InvalidOperationException("The command has no connection.");
        var client = connection.GetOpenClient();
        ValidateTransaction(connection);

        if (string.IsNullOrWhiteSpace(CommandText))
        {
            throw new InvalidOperationException("CommandText is empty.");
        }

        return (client, BuildNamedArgs());
    }

    private HranaExecuteResult ExecuteCore(bool wantRows)
        => Execute((client, args, token) => client.ExecuteStmt(CommandText, null, args, wantRows, Timeout, token));

    private Task<HranaExecuteResult> ExecuteCoreAsync(bool wantRows, CancellationToken cancellationToken)
        => ExecuteAsync(
            (client, args, token) => client.ExecuteStmtAsync(CommandText, null, args, wantRows, Timeout, token),
            cancellationToken);

    private T Execute<T>(Func<ITursoClient, List<NamedArg>, CancellationToken, T> send)
    {
        var (client, namedArgs) = PrepareExecution();

        using var execution = new CancellationTokenSource();
        Volatile.Write(ref _execution, execution);
        try
        {
            return send(client, namedArgs, execution.Token);
        }
        finally
        {
            Interlocked.CompareExchange(ref _execution, null, execution);
        }
    }

    private async Task<T> ExecuteAsync<T>(
        Func<ITursoClient, List<NamedArg>, CancellationToken, Task<T>> send, CancellationToken cancellationToken)
    {
        var (client, namedArgs) = PrepareExecution();

        using var execution = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Volatile.Write(ref _execution, execution);
        try
        {
            return await send(client, namedArgs, execution.Token).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.CompareExchange(ref _execution, null, execution);
        }
    }

    /// <summary>
    /// Maps ADO.NET parameters to Hrana named args (SQL uses :name, @name or $name bindings).
    /// Hrana only binds inputs, so any other <see cref="ParameterDirection"/> is rejected instead of being ignored,
    /// and so is a parameter without a name: a positional <c>?</c> has no name to bind, and sending it empty used to
    /// fail on the server with an unrelated error.
    /// </summary>
    internal List<NamedArg> BuildNamedArgs() => BuildNamedArgs(_parameters, Connection?.Formats);

    internal static List<NamedArg> BuildNamedArgs(TursoParameterCollection source, TursoFormats? formats)
    {
        var parameters = source.Items;
        var namedArgs = new List<NamedArg>(parameters.Count);
        for (var i = 0; i < parameters.Count; i++)
        {
            var parameter = parameters[i];
            if (parameter.Direction != ParameterDirection.Input)
            {
                throw new NotSupportedException(
                    $"Parameter '{parameter.ParameterName}' has direction {parameter.Direction}; only Input parameters are supported.");
            }

            namedArgs.Add(new NamedArg(NormalizeName(parameter.ParameterName, i), TursoValueBinder.Bind(parameter.Value, formats)));
        }

        return namedArgs;
    }

    // Removes the one prefix character (@, : or $) the SQL uses to mark a named parameter. Only one: "@@x" is the
    // parameter "@x", it must not collapse into "x" and silently bind to another name.
    internal static string NormalizeName(string parameterName, int index)
    {
        var name = parameterName.Length > 0 && parameterName[0] is '@' or ':' or '$'
            ? parameterName[1..]
            : parameterName;

        return name.Length > 0
            ? name
            : throw new InvalidOperationException(
                $"The parameter at index {index} has no name{(parameterName.Length > 0 ? $" (only the prefix '{parameterName}')" : string.Empty)}. "
                + "Turso binds parameters by name (:name, @name or $name); positional '?' parameters are not supported.");
    }
}
