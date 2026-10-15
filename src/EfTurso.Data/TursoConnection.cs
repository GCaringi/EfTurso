using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;

namespace EfTurso.Data;

/// <summary>
/// ADO.NET connection for Turso/libSQL via the Hrana protocol.
/// </summary>
public sealed class TursoConnection : DbConnection
{
    private string? _connectionString;
    private ConnectionState _state = ConnectionState.Closed;
    private HranaHttpClient? _client;

    public TursoConnection()
    {
    }

    public TursoConnection(string? connectionString)
    {
        _connectionString = connectionString;
    }

    public override string? ConnectionString
    {
        get => _connectionString;
        set => _connectionString = value;
    }

    public override string Database => "turso";
    public override string DataSource => _connectionString ?? string.Empty;
    public override string ServerVersion => "libSQL (Hrana)";

    public override ConnectionState State => _state;

    /// <summary>The underlying Hrana client; non-null while the connection is open.</summary>
    internal HranaHttpClient? Client => _client;

    /// <summary>
    /// Clears the current Hrana stream token so the next command starts a fresh session. Used by
    /// the EF Core retry strategy (<c>TursoRetryingExecutionStrategy</c>) between retry attempts so
    /// a retried command is never replayed against a stale or closed stream.
    /// </summary>
    internal void ResetStream() => _client?.ResetStream();

    /// <summary>
    /// Executes several statements as a single Hrana pipeline call, i.e. on one underlying libSQL
    /// session — see <see cref="HranaHttpClient.ExecuteBatchAsync"/>. Use this instead of several
    /// separate <see cref="DbCommand"/> executions whenever later statements depend on session state
    /// set by earlier ones (e.g. <c>PRAGMA foreign_keys</c>, an open <c>BEGIN</c>): on Turso Cloud
    /// that state is not guaranteed to survive a round trip back to the client and out again.
    /// </summary>
    public Task<IReadOnlyList<HranaStatementOutcome>> ExecuteBatchAsync(
        IReadOnlyList<HranaBatchStatement> statements,
        CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        return _client!.ExecuteBatchAsync(statements, cancellationToken);
    }

    public override void ChangeDatabase(string databaseName)
        => throw new NotSupportedException("ChangeDatabase is not supported by Turso/libSQL.");

    public override void Close()
    {
        _client?.Dispose();
        _client = null;
        _state = ConnectionState.Closed;
    }

    public override void Open()
    {
        if (_state == ConnectionState.Open)
        {
            return;
        }

        var builder = new TursoConnectionStringBuilder(_connectionString);
        var server = builder.Server;
        if (string.IsNullOrEmpty(server))
        {
            throw new InvalidOperationException(
                "The connection string must contain a 'Server' value (e.g. Server=https://<db>-<org>.turso.io).");
        }

        _client = new HranaHttpClient(server, builder.Token);
        _state = ConnectionState.Open;
    }

    /// <summary>Throws if the connection is not open.</summary>
    internal void EnsureOpen()
    {
        if (_state != ConnectionState.Open || _client is null)
        {
            throw new InvalidOperationException("The connection is not open.");
        }
    }

    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
    {
        EnsureOpen();
        return TursoTransaction.Begin(this, isolationLevel);
    }

    protected override async ValueTask<DbTransaction> BeginDbTransactionAsync(
        IsolationLevel isolationLevel, CancellationToken cancellationToken)
    {
        EnsureOpen();
        return await TursoTransaction.BeginAsync(this, isolationLevel, cancellationToken).ConfigureAwait(false);
    }

    protected override DbCommand CreateDbCommand()
        => new TursoCommand { Connection = this };

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Close();
        }
        base.Dispose(disposing);
    }
}
