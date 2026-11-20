using System.Data;
using System.Data.Common;

namespace EfTurso.Data;

/// <summary>
/// ADO.NET transaction for Turso/libSQL.
/// Transactions are modeled by sending BEGIN / COMMIT / ROLLBACK statements
/// over the same Hrana stream (the stream baton is managed by the connection's
/// <see cref="HranaHttpClient"/>).
/// </summary>
public sealed class TursoTransaction : DbTransaction
{
    private readonly TursoConnection _connection;
    private bool _completed;

    private TursoTransaction(TursoConnection connection, IsolationLevel isolationLevel)
    {
        _connection = connection;
        DbConnection = connection;
        IsolationLevel = isolationLevel;
    }

    internal static TursoTransaction Begin(TursoConnection connection, IsolationLevel isolationLevel)
    {
        var transaction = new TursoTransaction(connection, isolationLevel);
        transaction.Execute("BEGIN");
        connection.CurrentTransaction = transaction;
        return transaction;
    }

    internal static async Task<TursoTransaction> BeginAsync(
        TursoConnection connection, IsolationLevel isolationLevel, CancellationToken cancellationToken)
    {
        var transaction = new TursoTransaction(connection, isolationLevel);
        await transaction.ExecuteAsync("BEGIN", cancellationToken).ConfigureAwait(false);
        connection.CurrentTransaction = transaction;
        return transaction;
    }

    internal bool IsCompleted => _completed;

    // Called once the transaction is over: the connection accepts a new one and commands stop needing it.
    private void Complete()
    {
        _completed = true;
        if (ReferenceEquals(_connection.CurrentTransaction, this))
        {
            _connection.CurrentTransaction = null;
        }
    }

    public override IsolationLevel IsolationLevel { get; }

    protected override DbConnection? DbConnection { get; }

    public override void Commit()
    {
        Execute("COMMIT");
        Complete();
    }

    public override void Rollback()
    {
        Execute("ROLLBACK");
        Complete();
    }

    public override async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        await ExecuteAsync("COMMIT", cancellationToken).ConfigureAwait(false);
        Complete();
    }

    public override async Task RollbackAsync(CancellationToken cancellationToken = default)
    {
        await ExecuteAsync("ROLLBACK", cancellationToken).ConfigureAwait(false);
        Complete();
    }

    private void Execute(string sql)
    {
        var client = _connection.Client
            ?? throw new InvalidOperationException("The connection is not open.");
        client.ExecuteStmt(sql, null, null, wantRows: false);
    }

    private async Task ExecuteAsync(string sql, CancellationToken cancellationToken)
    {
        var client = _connection.Client
            ?? throw new InvalidOperationException("The connection is not open.");
        await client.ExecuteStmtAsync(sql, null, null, wantRows: false, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_completed)
        {
            try
            {
                // Roll back if the transaction was not committed or rolled back
                Execute("ROLLBACK");
            }
            catch
            {
                // Best effort — the stream may already have been closed by the server
            }

            Complete();
        }
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        if (!_completed)
        {
            try
            {
                // Roll back if the transaction was not committed or rolled back
                await ExecuteAsync("ROLLBACK", CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Best effort — the stream may already have been closed by the server
            }
        }
        Complete();
        await base.DisposeAsync().ConfigureAwait(false);
    }
}
