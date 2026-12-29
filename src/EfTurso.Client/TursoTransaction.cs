using System.Data;
using System.Data.Common;

namespace EfTurso.Client;

/// <summary>
/// ADO.NET transaction for Turso/libSQL.
/// Transactions are modeled by sending BEGIN / COMMIT / ROLLBACK statements
/// over the same Hrana stream (the stream baton is managed by the connection's
/// <see cref="HranaHttpClient"/>). Savepoints are <c>SAVEPOINT</c> / <c>RELEASE</c> / <c>ROLLBACK TO</c> on the same stream.
/// </summary>
public sealed class TursoTransaction : DbTransaction
{
    /// <summary>
    /// How long the rollback issued by <c>Dispose</c> may take. Dispose must not hang for the whole command
    /// timeout when the server is unreachable: the server discards an abandoned stream and its transaction anyway.
    /// </summary>
    internal static readonly TimeSpan DisposeRollbackTimeout = TimeSpan.FromSeconds(5);

    private readonly TursoConnection _connection;
    private bool _completed;

    private TursoTransaction(TursoConnection connection)
    {
        _connection = connection;
    }

    // Nothing is sent to the server here: the BEGIN goes at the head of the first request of the transaction (see
    // HranaHttpClient.BeginTransactionStream). That saves a round trip per transaction, and a transaction that never
    // runs a statement costs none. A problem with the server shows up at the first statement instead of here.
    internal static TursoTransaction Begin(TursoConnection connection)
    {
        var transaction = new TursoTransaction(connection);
        connection.GetOpenClient().BeginTransactionStream();
        connection.CurrentTransaction = transaction;
        return transaction;
    }

    // The transaction exists only once the server has accepted the BEGIN IMMEDIATE.
    internal static TursoTransaction BeginImmediate(TursoConnection connection)
    {
        connection.GetOpenClient().BeginImmediate();
        return connection.CurrentTransaction = new TursoTransaction(connection);
    }

    internal static async Task<TursoTransaction> BeginImmediateAsync(TursoConnection connection, CancellationToken cancellationToken)
    {
        await connection.GetOpenClient().BeginImmediateAsync(cancellationToken).ConfigureAwait(false);
        return connection.CurrentTransaction = new TursoTransaction(connection);
    }

    internal bool IsCompleted => _completed;

    // True while no statement has run in the transaction: its BEGIN is still waiting to travel with the first one (see
    // Begin), so the server knows nothing of the transaction and committing, rolling back or abandoning it needs no
    // request.
    private bool NotStartedOnServer => _connection.TransactionNotStartedOnServer;

    /// <summary>
    /// Why the rollback issued by <c>Dispose</c> / <c>DisposeAsync</c> failed, or <see langword="null" />. Dispose
    /// cannot throw, so the reason is kept here for diagnostics and tests.
    /// </summary>
    internal Exception? DisposeRollbackFailure { get; private set; }

    // Called once the transaction is over: the connection accepts a new one and commands stop needing it.
    private void Complete()
    {
        _completed = true;
        if (ReferenceEquals(_connection.CurrentTransaction, this))
        {
            _connection.CurrentTransaction = null;
        }

        // Back to one stream per request. A closed connection has no client left to tell.
        _connection.EndTransactionStreamIfOpen();
    }

    // Committing, rolling back or saving on a finished transaction is a programming error: say so instead of
    // sending the statement and returning an opaque error from the server.
    private void EnsureActive()
    {
        if (_completed)
        {
            throw new InvalidOperationException("This transaction has already been committed or rolled back.");
        }
    }

    /// <summary>
    /// Always <see cref="System.Data.IsolationLevel.Serializable" />: it is what a SQLite transaction gives, whatever level
    /// was requested (a stronger level than requested satisfies the request).
    /// </summary>
    public override IsolationLevel IsolationLevel => IsolationLevel.Serializable;

    /// <summary>The connection of the transaction, or <see langword="null" /> once it is committed or rolled back.</summary>
    protected override DbConnection? DbConnection => _completed ? null : _connection;

    public override void Commit()
    {
        EnsureActive();
        if (!NotStartedOnServer)
        {
            Execute("COMMIT");
        }

        Complete();
    }

    public override void Rollback()
    {
        EnsureActive();
        if (!NotStartedOnServer)
        {
            Execute("ROLLBACK");
        }

        Complete();
    }

    public override async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        EnsureActive();
        if (!NotStartedOnServer)
        {
            await ExecuteAsync("COMMIT", cancellationToken).ConfigureAwait(false);
        }

        Complete();
    }

    public override async Task RollbackAsync(CancellationToken cancellationToken = default)
    {
        EnsureActive();
        if (!NotStartedOnServer)
        {
            await ExecuteAsync("ROLLBACK", cancellationToken).ConfigureAwait(false);
        }

        Complete();
    }

    // ---- savepoints (EF Core uses them to make SaveChanges recoverable inside a user transaction)

    /// <summary>Savepoints are supported: <c>SAVEPOINT</c>, <c>RELEASE</c> and <c>ROLLBACK TO</c> are plain SQLite.</summary>
    public override bool SupportsSavepoints => true;

    /// <summary>Creates a savepoint with the given name.</summary>
    public override void Save(string savepointName)
    {
        EnsureActive();
        Execute("SAVEPOINT " + QuoteSavepoint(savepointName));
    }

    /// <summary>Rolls back to the savepoint. The savepoint and the transaction stay active.</summary>
    public override void Rollback(string savepointName)
    {
        EnsureActive();
        Execute("ROLLBACK TO SAVEPOINT " + QuoteSavepoint(savepointName));
    }

    /// <summary>Releases the savepoint (and the ones created after it); its changes stay in the transaction.</summary>
    public override void Release(string savepointName)
    {
        EnsureActive();
        Execute("RELEASE SAVEPOINT " + QuoteSavepoint(savepointName));
    }

    /// <inheritdoc cref="Save(string)" />
    public override async Task SaveAsync(string savepointName, CancellationToken cancellationToken = default)
    {
        EnsureActive();
        await ExecuteAsync("SAVEPOINT " + QuoteSavepoint(savepointName), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc cref="Rollback(string)" />
    public override async Task RollbackAsync(string savepointName, CancellationToken cancellationToken = default)
    {
        EnsureActive();
        await ExecuteAsync("ROLLBACK TO SAVEPOINT " + QuoteSavepoint(savepointName), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc cref="Release(string)" />
    public override async Task ReleaseAsync(string savepointName, CancellationToken cancellationToken = default)
    {
        EnsureActive();
        await ExecuteAsync("RELEASE SAVEPOINT " + QuoteSavepoint(savepointName), cancellationToken).ConfigureAwait(false);
    }

    // The name is user (or EF) input and ends up in SQL: quote it as an identifier.
    private static string QuoteSavepoint(string savepointName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(savepointName);
        return "\"" + savepointName.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    private void Execute(string sql, TimeSpan? timeout = null)
    {
        _connection.GetOpenClient().ExecuteStmt(sql, null, null, wantRows: false, timeout);
    }

    private async Task ExecuteAsync(string sql, CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        await _connection.GetOpenClient().ExecuteStmtAsync(sql, null, null, wantRows: false, timeout, cancellationToken).ConfigureAwait(false);
    }

    // What a failed rollback on dispose can legitimately be: the server or the network is gone, the stream was
    // lost, the request timed out, or the connection is closed already (ObjectDisposedException is an
    // InvalidOperationException). Anything else (OutOfMemoryException, a bug) is not ours to hide.
    private static bool IsExpectedRollbackFailure(Exception exception)
        => exception is TursoException or HttpRequestException or TimeoutException or OperationCanceledException
            or InvalidOperationException;

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_completed)
        {
            try
            {
                // Roll back if the transaction was not committed or rolled back
                if (!NotStartedOnServer)
                {
                    Execute("ROLLBACK", DisposeRollbackTimeout);
                }
            }
            catch (Exception ex) when (IsExpectedRollbackFailure(ex))
            {
                // Best effort: the stream may already be gone. The reason is kept, never thrown from Dispose.
                DisposeRollbackFailure = ex;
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
                if (!NotStartedOnServer)
                {
                    await ExecuteAsync("ROLLBACK", CancellationToken.None, DisposeRollbackTimeout).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (IsExpectedRollbackFailure(ex))
            {
                // Best effort: the stream may already be gone. The reason is kept, never thrown from Dispose.
                DisposeRollbackFailure = ex;
            }

            Complete();
        }

        await base.DisposeAsync().ConfigureAwait(false);
    }
}
