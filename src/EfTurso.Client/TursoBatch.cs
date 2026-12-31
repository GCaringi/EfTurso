using System.Data;
using System.Data.Common;

namespace EfTurso.Client;

/// <summary>
/// An ADO.NET batch of statements (<see cref="DbBatch" />) on a Turso connection.
/// </summary>
/// <remarks>
/// All the statements go to the server in <b>one request</b> (a Hrana <c>batch</c>): each step runs only if the
/// previous one succeeded, so the batch stops at the first failure. The statements before it have run, the ones after
/// it have not, and a <see cref="TursoException" /> names the index of the failed one. A statement that does not
/// parse fails the batch too, but whether the statements before it ran depends on the server (a local sqld rejects
/// the whole batch first, Turso Cloud runs the earlier ones). Like any other command, a batch is not
/// atomic unless it runs in a transaction. <see cref="Timeout" /> and <see cref="Cancel" /> apply to the batch as a
/// whole. <see cref="DbBatch.ExecuteReaderAsync(CancellationToken)" /> returns one result set per statement that
/// returns columns (statements such as <c>INSERT</c> produce none), read with <c>NextResult()</c>.
/// </remarks>
public sealed class TursoBatch : DbBatch
{
    private readonly TursoBatchCommandCollection _commands = new();
    private TursoConnection? _connection;
    private DbTransaction? _transaction;
    private int? _timeout;

    // The cancellation source of the execution in progress, if any. Cancel() fires it from another thread.
    private CancellationTokenSource? _execution;

    /// <summary>Creates an empty batch.</summary>
    public TursoBatch()
    {
    }

    /// <summary>The statements of the batch.</summary>
    public new TursoBatchCommandCollection BatchCommands => _commands;

    /// <inheritdoc />
    protected override DbBatchCommandCollection DbBatchCommands => _commands;

    /// <inheritdoc />
    protected override DbConnection? DbConnection
    {
        get => _connection;
        set => _connection = value switch
        {
            null => null,
            TursoConnection connection => connection,
            _ => throw new ArgumentException($"A Turso batch needs a {nameof(TursoConnection)}.", nameof(value)),
        };
    }

    /// <summary>The transaction the statements run in; see <see cref="TursoCommand" /> for the rules.</summary>
    protected override DbTransaction? DbTransaction
    {
        get => _transaction;
        set => _transaction = value;
    }

    /// <summary>
    /// How long, in seconds, the whole batch may take before it is abandoned with a <see cref="TimeoutException" />
    /// (see <see cref="TursoCommand.CommandTimeout" />); 0 means no limit.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public override int Timeout
    {
        get => _timeout ?? _connection?.DefaultTimeout ?? TursoCommand.DefaultCommandTimeout;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _timeout = value;
        }
    }

    /// <inheritdoc />
    protected override DbBatchCommand CreateDbBatchCommand() => new TursoBatchCommand();

    /// <summary>
    /// Cancels the batch in progress on another thread: it ends with an <see cref="OperationCanceledException" />. The
    /// server may still run the statements of a request it already received. Does nothing when the batch is idle.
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

    /// <summary>Hrana sends statements as text: there is nothing to prepare.</summary>
    public override void Prepare()
    {
    }

    /// <inheritdoc />
    public override Task PrepareAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    // ---- execution

    /// <summary>Runs the batch and returns the number of rows affected by all its statements.</summary>
    public override int ExecuteNonQuery()
        => Total(Run(wantRows: false));

    /// <inheritdoc cref="ExecuteNonQuery" />
    public override async Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken = default)
        => Total(await RunAsync(wantRows: false, cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// Runs the batch and returns the first column of the first row of the first statement that returns rows:
    /// <see langword="null" /> when there is none, <see cref="DBNull.Value" /> for a NULL.
    /// </summary>
    public override object? ExecuteScalar()
        => FirstValue(Run(wantRows: true));

    /// <inheritdoc cref="ExecuteScalar" />
    public override async Task<object?> ExecuteScalarAsync(CancellationToken cancellationToken = default)
        => FirstValue(await RunAsync(wantRows: true, cancellationToken).ConfigureAwait(false));

    /// <inheritdoc />
    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
    {
        ThrowIfSchemaOnly(behavior);
        return ToReader(Run(wantRows: true), _connection, behavior);
    }

    /// <inheritdoc />
    protected override async Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken)
    {
        ThrowIfSchemaOnly(behavior);
        return ToReader(await RunAsync(wantRows: true, cancellationToken).ConfigureAwait(false), _connection, behavior);
    }

    // Running the statements is what the caller asked not to do.
    private static void ThrowIfSchemaOnly(CommandBehavior behavior)
    {
        if ((behavior & CommandBehavior.SchemaOnly) != 0)
        {
            throw new NotSupportedException(
                $"A {nameof(TursoBatch)} does not support CommandBehavior.SchemaOnly. Use a {nameof(TursoCommand)} for each statement.");
        }
    }

    private IReadOnlyList<HranaExecuteResult> Run(bool wantRows)
    {
        var (client, commands, statements) = Validate(wantRows);

        using var execution = new CancellationTokenSource();
        Volatile.Write(ref _execution, execution);
        try
        {
            var results = client.ExecuteChain(statements, Limit, execution.Token);
            Record(commands, results);
            return results;
        }
        finally
        {
            Interlocked.CompareExchange(ref _execution, null, execution);
        }
    }

    private async Task<IReadOnlyList<HranaExecuteResult>> RunAsync(bool wantRows, CancellationToken cancellationToken)
    {
        var (client, commands, statements) = Validate(wantRows);

        using var execution = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Volatile.Write(ref _execution, execution);
        try
        {
            var results = await client.ExecuteChainAsync(statements, Limit, execution.Token).ConfigureAwait(false);
            Record(commands, results);
            return results;
        }
        finally
        {
            Interlocked.CompareExchange(ref _execution, null, execution);
        }
    }

    private TimeSpan Limit
        => Timeout is > 0 and var seconds ? TimeSpan.FromSeconds(seconds) : System.Threading.Timeout.InfiniteTimeSpan;

    // Checks everything that can be checked without a request (connection, transaction, statements, parameters) and
    // builds the statements, so a mistake fails before anything is sent.
    private (ITursoClient Client, List<TursoBatchCommand> Commands, List<HranaBatchStatement> Statements) Validate(bool wantRows)
    {
        var connection = _connection ?? throw new InvalidOperationException("The batch has no connection.");
        var client = connection.GetOpenClient();
        TursoCommand.ValidateTransaction(connection, _transaction);

        var commands = _commands.Typed.ToList();
        if (commands.Count == 0)
        {
            throw new InvalidOperationException("The batch has no commands.");
        }

        var statements = new List<HranaBatchStatement>(commands.Count);
        foreach (var command in commands)
        {
            if (string.IsNullOrWhiteSpace(command.CommandText))
            {
                throw new InvalidOperationException("A command of the batch has no CommandText.");
            }

            command.RecordsAffectedValue = -1;
            statements.Add(new HranaBatchStatement(
                command.CommandText, null, TursoCommand.BuildNamedArgs(command.Parameters, connection.Formats), wantRows));
        }

        return (client, commands, statements);
    }

    private static void Record(List<TursoBatchCommand> commands, IReadOnlyList<HranaExecuteResult> results)
    {
        for (var i = 0; i < commands.Count; i++)
        {
            commands[i].RecordsAffectedValue = TursoCommand.ToInt32(results[i].AffectedRowCount);
        }
    }

    private static int Total(IReadOnlyList<HranaExecuteResult> results)
    {
        long total = 0;
        foreach (var result in results)
        {
            total += result.AffectedRowCount;
        }

        return TursoCommand.ToInt32(total);
    }

    private static object? FirstValue(IReadOnlyList<HranaExecuteResult> results)
    {
        foreach (var result in results)
        {
            if (result.Columns.Count > 0)
            {
                return result.Rows.Count == 0 ? null : result.Rows[0][0];
            }
        }

        return null;
    }

    // One result set per statement that returns columns. Shared with a TursoCommand that carries several statements.
    internal static TursoDataReader ToReader(
        IReadOnlyList<HranaExecuteResult> results, TursoConnection? connection, CommandBehavior behavior)
    {
        var sets = results
            .Where(r => r.Columns.Count > 0)
            .Select(r => new ReaderResultSet(r.Columns, r.DeclaredTypes, r.Rows))
            .ToList();
        if (sets.Count == 0)
        {
            sets.Add(new ReaderResultSet([], null, []));
        }

        var affected = results.Sum(r => r.AffectedRowCount);
        var connectionToClose = (behavior & CommandBehavior.CloseConnection) != 0 ? connection : null;
        return new TursoDataReader(sets, TursoCommand.ToInt32(affected), connectionToClose, connection?.Formats);
    }
}
