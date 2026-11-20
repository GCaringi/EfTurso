using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;

namespace EfTurso.Data;

/// <summary>
/// ADO.NET connection for Turso/libSQL via the Hrana protocol.
/// </summary>
public sealed class TursoConnection : DbConnection
{
    private string? _connectionString;
    private TursoConnectionStringBuilder? _parsed;
    private ConnectionState _state = ConnectionState.Closed;
    private HranaHttpClient? _client;

    public TursoConnection()
    {
    }

    public TursoConnection(string? connectionString)
    {
        _connectionString = connectionString;
    }

    // Same contract as DbConnection: reads never return null, writes accept null.
    [AllowNull]
    public override string ConnectionString
    {
        get => _connectionString ?? string.Empty;
        set
        {
            _connectionString = value;
            _parsed = null;
        }
    }

    /// <summary>The database name from the connection string, or an empty string when none is set.</summary>
    public override string Database => TryParse()?.Database ?? string.Empty;

    /// <summary>
    /// The host of the <c>Server</c> value only (e.g. <c>my-db-org.turso.io</c>). EF Core and
    /// diagnostics write this property to their logs, so it must never expose the auth token or any
    /// other part of the connection string.
    /// </summary>
    public override string DataSource
        => Uri.TryCreate(TryParse()?.Server, UriKind.Absolute, out var uri) ? uri.Host : string.Empty;

    /// <summary>The connection string parsed once and cached until <see cref="ConnectionString"/> changes.</summary>
    private TursoConnectionStringBuilder Parsed
        => _parsed ??= new TursoConnectionStringBuilder(_connectionString);

    /// <summary>
    /// Like <see cref="Parsed"/>, but a malformed connection string yields <see langword="null"/>: property
    /// getters such as <see cref="DataSource"/> are read by logging and must not throw. <see cref="Open"/>
    /// reports the error.
    /// </summary>
    private TursoConnectionStringBuilder? TryParse()
    {
        try
        {
            return Parsed;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    public override string ServerVersion => "libSQL (Hrana)";

    public override ConnectionState State => _state;

    /// <summary>The pending transaction of this connection, or <see langword="null" />. Set and cleared by <see cref="TursoTransaction" />.</summary>
    internal TursoTransaction? CurrentTransaction { get; set; }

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
    internal Task<IReadOnlyList<HranaStatementOutcome>> ExecuteBatchAsync(
        IReadOnlyList<HranaBatchStatement> statements,
        CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        return _client!.ExecuteBatchAsync(statements, cancellationToken: cancellationToken);
    }

    public override void ChangeDatabase(string databaseName)
        => throw new NotSupportedException("ChangeDatabase is not supported by Turso/libSQL.");

    public override void Close()
    {
        // The stream (and the transaction on it) goes away with the client.
        CurrentTransaction = null;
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

        var builder = Parsed;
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

    // SQLite has no nested transactions: a second BEGIN on the same stream fails on the server with an
    // opaque error, so it is rejected up front like SqlClient does for parallel transactions.
    private void ThrowIfTransactionPending()
    {
        if (CurrentTransaction is not null)
        {
            throw new InvalidOperationException(
                "A transaction is already pending on this connection; Turso does not support nested or parallel transactions. "
                + "Commit or roll back the current transaction first.");
        }
    }

    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
    {
        EnsureOpen();
        ThrowIfTransactionPending();
        return TursoTransaction.Begin(this, isolationLevel);
    }

    protected override async ValueTask<DbTransaction> BeginDbTransactionAsync(
        IsolationLevel isolationLevel, CancellationToken cancellationToken)
    {
        EnsureOpen();
        ThrowIfTransactionPending();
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
