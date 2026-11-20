using System.Data;
using System.Data.Common;

namespace EfTurso.Data;

/// <summary>
/// An ADO.NET batch of statements (<see cref="DbBatch" />) on a Turso connection.
/// </summary>
/// <remarks>
/// The statements run one after the other on the connection's stream, each as a <see cref="TursoCommand" /> with the
/// batch's transaction and <see cref="Timeout" />, and the batch stops at the first one that fails: the statements
/// before it have run, the ones after it have not. Like any other command, a batch is not atomic unless it runs in a
/// transaction. <see cref="DbBatch.ExecuteReaderAsync(CancellationToken)" /> returns one result set per statement that
/// returns columns (statements such as <c>INSERT</c> produce none), read with <c>NextResult()</c>.
/// </remarks>
public sealed class TursoBatch : DbBatch
{
    private readonly TursoBatchCommandCollection _commands = new();
    private TursoConnection? _connection;
    private DbTransaction? _transaction;
    private int _timeout = TursoCommand.DefaultCommandTimeout;

    // Cancel() support: the command running right now, and a flag for the statements that have not started.
    private TursoCommand? _running;
    private volatile bool _cancelRequested;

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
    /// How long, in seconds, each statement may take (see <see cref="TursoCommand.CommandTimeout" />); 0 means no limit.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public override int Timeout
    {
        get => _timeout;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _timeout = value;
        }
    }

    /// <inheritdoc />
    protected override DbBatchCommand CreateDbBatchCommand() => new TursoBatchCommand();

    /// <summary>Cancels the statement in progress and the ones that have not started yet.</summary>
    public override void Cancel()
    {
        _cancelRequested = true;
        Volatile.Read(ref _running)?.Cancel();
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
        => ToReader(Run(wantRows: true), behavior);

    /// <inheritdoc />
    protected override async Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken)
        => ToReader(await RunAsync(wantRows: true, cancellationToken).ConfigureAwait(false), behavior);

    private List<HranaExecuteResult> Run(bool wantRows)
    {
        var commands = Validate(out var connection);
        var results = new List<HranaExecuteResult>(commands.Count);
        try
        {
            foreach (var batchCommand in commands)
            {
                ThrowIfCancelled();
                var command = CreateCommand(connection, batchCommand);
                Volatile.Write(ref _running, command);
                var result = command.ExecuteCore(wantRows);
                batchCommand.RecordsAffectedValue = TursoCommand.ToInt32(result.AffectedRowCount);
                results.Add(result);
            }
        }
        finally
        {
            Volatile.Write(ref _running, null);
        }

        return results;
    }

    private async Task<List<HranaExecuteResult>> RunAsync(bool wantRows, CancellationToken cancellationToken)
    {
        var commands = Validate(out var connection);
        var results = new List<HranaExecuteResult>(commands.Count);
        try
        {
            foreach (var batchCommand in commands)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ThrowIfCancelled();
                var command = CreateCommand(connection, batchCommand);
                Volatile.Write(ref _running, command);
                var result = await command.ExecuteCoreAsync(wantRows, cancellationToken).ConfigureAwait(false);
                batchCommand.RecordsAffectedValue = TursoCommand.ToInt32(result.AffectedRowCount);
                results.Add(result);
            }
        }
        finally
        {
            Volatile.Write(ref _running, null);
        }

        return results;
    }

    // Validates the batch and resets the cancellation flag for a new execution.
    private List<TursoBatchCommand> Validate(out TursoConnection connection)
    {
        connection = _connection ?? throw new InvalidOperationException("The batch has no connection.");
        var commands = _commands.Typed.ToList();
        if (commands.Count == 0)
        {
            throw new InvalidOperationException("The batch has no commands.");
        }

        foreach (var command in commands)
        {
            command.RecordsAffectedValue = -1;
        }

        _cancelRequested = false;
        return commands;
    }

    private void ThrowIfCancelled()
    {
        if (_cancelRequested)
        {
            throw new OperationCanceledException("The batch was cancelled.");
        }
    }

    private TursoCommand CreateCommand(TursoConnection connection, TursoBatchCommand batchCommand)
    {
        var command = new TursoCommand(batchCommand.CommandText, connection)
        {
            Transaction = _transaction,
            CommandTimeout = _timeout,
        };
        foreach (TursoParameter parameter in batchCommand.Parameters)
        {
            command.Parameters.Add(parameter);
        }

        return command;
    }

    private static int Total(List<HranaExecuteResult> results)
    {
        long total = 0;
        foreach (var result in results)
        {
            total += result.AffectedRowCount;
        }

        return TursoCommand.ToInt32(total);
    }

    private static object? FirstValue(List<HranaExecuteResult> results)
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

    private TursoDataReader ToReader(List<HranaExecuteResult> results, CommandBehavior behavior)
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
        var connectionToClose = (behavior & CommandBehavior.CloseConnection) != 0 ? _connection : null;
        return new TursoDataReader(sets, TursoCommand.ToInt32(affected), connectionToClose);
    }
}
