using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace EfTurso.Client;

/// <summary>
/// ADO.NET connection to a Turso/libSQL server, with the Hrana protocol. The <c>TursoSqliteDataSource</c> of the package
/// EfTurso.Data, and <c>UseTurso</c>, create one that opens a local SQLite file too.
/// </summary>
public sealed partial class TursoConnection : DbConnection
{
    private string? _connectionString;
    private LocalEngine? _engine;
    private TursoConnectionStringBuilder? _parsed;
    private ConnectionState _state = ConnectionState.Closed;
    private ITursoClient? _client;
    private string? _serverVersion;
    private System.Net.Http.HttpClient? _httpClient;

    public TursoConnection()
    {
    }

    public TursoConnection(string? connectionString)
    {
        _connectionString = connectionString;
    }

    /// <summary>
    /// Creates a connection that sends its requests through an <see cref="System.Net.Http.HttpClient"/> of the
    /// application. See <see cref="HttpClient"/>.
    /// </summary>
    public TursoConnection(string? connectionString, System.Net.Http.HttpClient httpClient)
    {
        _connectionString = connectionString;
        HttpClient = httpClient;
    }

    internal TursoConnection(string? connectionString, LocalEngine engine)
    {
        _connectionString = connectionString;
        _engine = engine;
    }

    /// <summary>
    /// What opens a local file, and the engine a server is expected to run; <see langword="null"/> for a connection that
    /// can only reach a server, until it is given to a context.
    /// </summary>
    internal LocalEngine? Engine
    {
        get => _engine;
        set
        {
            _engine = value;
            if (_client is HranaHttpClient client)
            {
                client.ForeignKeys = ServerForeignKeys(Parsed); // the connection was open already
            }
        }
    }

    // What to say to the server about the foreign keys: what is written in the connection string, or else to turn them on
    // where the engine leaves them off. Null says nothing, for libSQL, which enforces them by itself (#330).
    private bool? ServerForeignKeys(TursoConnectionStringBuilder builder)
        => builder.WrittenForeignKeys
            ?? (_engine is { ServerLeavesForeignKeysOff: true } || HranaHttpClient.IsTursoDatabaseUrl(builder.Server ?? string.Empty) ? true : null);

    /// <summary>
    /// An <see cref="System.Net.Http.HttpClient"/> the application owns (for example from <c>IHttpClientFactory</c>
    /// with resilience, logging or proxy handlers), used instead of the client the provider shares per server. It
    /// can only be set while the connection is closed. The provider never disposes it and never changes its handler,
    /// base address or <see cref="System.Net.Http.HttpClient.Timeout"/>: set that timeout longer than your command
    /// timeouts, or the client ends a long command first. <c>ConnectionLifetime</c> and <c>ConnectTimeout</c> of the
    /// connection string do not apply (they belong to the handler); the token, <c>MaxResponseSize</c>, the command
    /// timeout and cancellation do.
    /// </summary>
    /// <exception cref="InvalidOperationException">The connection is open.</exception>
    public System.Net.Http.HttpClient? HttpClient
    {
        get => _httpClient;
        set
        {
            if (_state != ConnectionState.Closed)
            {
                throw new InvalidOperationException("The HttpClient cannot be changed while the connection is open.");
            }

            _httpClient = value;
        }
    }

    // Same contract as DbConnection: reads never return null, writes accept null.
    [AllowNull]
    public override string ConnectionString
    {
        get => _connectionString ?? string.Empty;
        set
        {
            // ADO.NET: the connection string cannot change under an open connection.
            if (_state != ConnectionState.Closed)
            {
                throw new InvalidOperationException("The connection string cannot be changed while the connection is open.");
            }

            _connectionString = value;
            _parsed = null;
            _formats = null;
            _defaultTimeout = null;
        }
    }

    /// <summary>The database name from the connection string, or an empty string when none is set.</summary>
    public override string Database => TryParse()?.Database ?? string.Empty;

    /// <summary>
    /// The path of a local file, or the host of the <c>Server</c> value only (e.g. <c>my-db-org.turso.io</c>). EF Core and
    /// diagnostics write this property to their logs, so it must never expose the auth token or any
    /// other part of the connection string.
    /// </summary>
    public override string DataSource
        => LocalPath ?? (Uri.TryCreate(TryParse()?.Server, UriKind.Absolute, out var uri) ? uri.Host : string.Empty);

    /// <summary>The path of a local file or <c>:memory:</c>; <see langword="null"/> for a server.</summary>
    internal string? LocalPath
    {
        get
        {
            try
            {
                return Parsed.LocalPath;
            }
            catch (ArgumentException)
            {
                return null; // see TryParse
            }
        }
    }

    private TursoFormats? _formats;
    private int? _defaultTimeout;

    /// <summary>How the values are stored.</summary>
    /// <exception cref="ArgumentException">The connection string is not valid.</exception>
    internal TursoFormats Formats => _formats ??= Parsed.GetFormats();

    /// <summary>Whether the connection string asks to only read a local file.</summary>
    /// <exception cref="ArgumentException">The connection string is not valid.</exception>
    internal bool IsReadOnly => Parsed.Mode == TursoOpenMode.ReadOnly;

    /// <summary>The timeout of the commands without one of their own. A wrong value is reported by <see cref="Open"/>.</summary>
    internal int DefaultTimeout
    {
        get
        {
            try
            {
                return _defaultTimeout ??= Parsed.DefaultTimeout ?? TursoCommand.DefaultCommandTimeout;
            }
            catch (ArgumentException)
            {
                return TursoCommand.DefaultCommandTimeout;
            }
        }
    }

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

    /// <summary>
    /// The SQLite version of the server (<c>sqlite_version()</c>), asked once per open connection and kept until
    /// <see cref="Close" />. Reading it needs an open connection and a round trip.
    /// </summary>
    /// <exception cref="InvalidOperationException">The connection is closed.</exception>
    public override string ServerVersion
    {
        get
        {
            EnsureOpen();
            if (_serverVersion is null)
            {
                using var command = new TursoCommand("SELECT sqlite_version()", this, CurrentTransaction);
                _serverVersion = Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture) ?? string.Empty;
            }

            return _serverVersion;
        }
    }

    /// <summary>The factory that creates the ADO.NET objects of this provider.</summary>
    protected override DbProviderFactory DbProviderFactory => TursoFactory.Instance;

    public override ConnectionState State => _state;

    /// <summary>The pending transaction of this connection, or <see langword="null" />. Set and cleared by <see cref="TursoTransaction" />.</summary>
    internal TursoTransaction? CurrentTransaction { get; set; }

    /// <summary>
    /// The underlying client of an open connection. Throws <see cref="InvalidOperationException"/> when the
    /// connection is not open, so callers get a non-nullable client without a <c>!</c>.
    /// </summary>
    internal ITursoClient GetOpenClient()
    {
        EnsureOpen();
        return _client!;
    }

    /// <summary>
    /// Clears the current Hrana stream token so the next command starts a fresh session. Used by
    /// the EF Core retry strategy (<c>TursoRetryingExecutionStrategy</c>) between retry attempts so
    /// a retried command is never replayed against a stale or closed stream.
    /// </summary>
    internal void ResetStream() => _client?.ResetStream();

    /// <summary>
    /// Executes several statements as a single Hrana pipeline call, i.e. on one underlying libSQL
    /// session — see <see cref="HranaHttpClient.ExecuteBatchAsync"/>. Use this instead of several
    /// separate <see cref="DbCommand"/> executions when later statements depend on session state set by
    /// earlier ones (e.g. <c>PRAGMA foreign_keys</c>) outside a transaction: there every execution gets a
    /// new session.
    /// </summary>
    internal Task<IReadOnlyList<HranaStatementOutcome>> ExecuteBatchAsync(
        IReadOnlyList<HranaBatchStatement> statements,
        CancellationToken cancellationToken = default)
    {
        return GetOpenClient().ExecuteBatchAsync(statements, cancellationToken: cancellationToken);
    }

    public override void ChangeDatabase(string databaseName)
        => throw new NotSupportedException("ChangeDatabase is not supported by Turso/libSQL.");

    public override void Close()
    {
        // The stream (and the transaction on it) goes away with the client.
        CurrentTransaction = null;
        _client?.Dispose();
        _client = null;
        _serverVersion = null;
        SetState(ConnectionState.Closed);
    }

    /// <summary>
    /// Closes the connection without blocking the thread. If a transaction was left open, the server is asked to drop
    /// its stream and the answer is awaited for at most 2 seconds; a failure is ignored, because the server
    /// discards an abandoned stream by itself. The connection is already closed when this method returns its task.
    /// </summary>
    public override async Task CloseAsync()
    {
        // Everything of this connection is cleared before the await: it can be opened again meanwhile, and what comes
        // after the await must not touch the new client.
        var client = _client;
        CurrentTransaction = null;
        _client = null;
        _serverVersion = null;
        SetState(ConnectionState.Closed);

        if (client is not null)
        {
            await client.DisposeAsync().ConfigureAwait(false);
        }
    }

    // Moves to a new state and raises StateChange, as ADO.NET connections do. No event when nothing changes.
    private void SetState(ConnectionState newState)
    {
        var original = _state;
        if (original == newState)
        {
            return;
        }

        _state = newState;
        OnStateChange(new StateChangeEventArgs(original, newState));
    }

    /// <summary>
    /// Prepares the connection. A local file is opened, and created if it does not exist. <b>A server is not contacted</b>: the Hrana protocol is plain HTTP requests, so a
    /// wrong URL, a bad token or a network failure only show up when the first command runs (as a
    /// <see cref="HranaException" /> or <see cref="HttpRequestException" />). Only the connection string is
    /// validated here. To check reachability and credentials up front, run a cheap command such as
    /// <c>SELECT 1</c> or read <see cref="ServerVersion" />.
    /// </summary>
    /// <exception cref="InvalidOperationException">The connection string has neither a <c>Server</c> nor a <c>Data Source</c>
    /// value, or it names a local file and this connection can only reach a server.</exception>
    /// <exception cref="ArgumentException">A value of the connection string is wrong, or does not apply to the database.</exception>
    /// <exception cref="TursoException">The local file cannot be opened.</exception>
    public override void Open()
    {
        if (_state == ConnectionState.Open)
        {
            return;
        }

        // A wrong option fails here, not at the first command that needs it.
        var builder = Parsed;
        builder.Validate();
        _ = builder.DefaultTimeout;
        _ = Formats;
        var foreignKeys = builder.ForeignKeys;
        if (builder.LocalPath is { } path)
        {
            OpenLocal(path, builder.Mode, foreignKeys);
            return;
        }

        ThrowIfServerHasFunctions();
        var serverForeignKeys = ServerForeignKeys(builder);
        var streaming = builder.Streaming;
        var server = builder.Server;
        if (string.IsNullOrEmpty(server))
        {
            throw new InvalidOperationException(
                "The connection string must contain a 'Server' value (e.g. Server=https://<db>-<org>.turso.io), or a 'Data Source' value for a local file.");
        }

        _client = _httpClient is { } provided
            ? new HranaHttpClient(server, provided, builder.Token, builder.MaxResponseSize) { ForeignKeys = serverForeignKeys }
            : new HranaHttpClient(
                server,
                builder.Token,
                builder.MaxResponseSize,
                builder.ConnectionLifetime is { } seconds ? TimeSpan.FromSeconds(seconds) : null,
                builder.ConnectTimeout is { } connect ? TimeSpan.FromSeconds(connect) : null)
            {
                ForeignKeys = serverForeignKeys,
            };
        Streaming = streaming;
        SetState(ConnectionState.Open);
    }

    private void OpenLocal(string path, TursoOpenMode mode, bool foreignKeys)
    {
        var engine = Engine ?? throw new InvalidOperationException(
            "This connection can only reach a server. To open a local file create it with TursoSqliteDataSource, of the package EfTurso.Data.");
        var client = engine.Open(path, mode, foreignKeys);
        try
        {
            RegisterAll((LocalClient)client);
        }
        catch
        {
            client.Dispose();
            throw;
        }

        _client = client;
        Streaming = false; // it is about the answers of a server
        SetState(ConnectionState.Open);
    }

    /// <summary>Whether the open connection has <c>Streaming=true</c>.</summary>
    internal bool Streaming { get; private set; }

    /// <summary>Tells the client its transaction is over, if the connection still has one.</summary>
    internal void EndTransactionStreamIfOpen() => _client?.EndTransactionStream();

    /// <summary>Whether the pending transaction has not reached the server yet, because no statement ran in it.</summary>
    internal bool TransactionNotStartedOnServer => _client?.BeginPending ?? false;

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

    // SQLite transactions are serializable, and a stronger level than the requested one satisfies the request, so
    // every defined level is accepted and TursoTransaction.IsolationLevel reports what is really in effect.
    // Chaos (a level SQL Server does not offer either) and values outside the enum are rejected.
    private static void ValidateIsolationLevel(IsolationLevel isolationLevel)
    {
        if (isolationLevel == IsolationLevel.Chaos)
        {
            throw new ArgumentException("IsolationLevel.Chaos is not supported by Turso.", nameof(isolationLevel));
        }

        if (!Enum.IsDefined(isolationLevel))
        {
            throw new ArgumentOutOfRangeException(nameof(isolationLevel), isolationLevel, "Not a valid isolation level.");
        }
    }

    /// <summary>
    /// Begins a transaction. Nothing is sent to a server: the <c>BEGIN</c> travels with the first statement.
    /// </summary>
    /// <exception cref="InvalidOperationException">The connection is closed, or a transaction is already pending.</exception>
    public new TursoTransaction BeginTransaction() => BeginTransaction(IsolationLevel.Unspecified);

    /// <inheritdoc cref="BeginTransaction()"/>
    /// <param name="isolationLevel">Any defined level but <see cref="IsolationLevel.Chaos"/>. The transaction is always serializable.</param>
    public new TursoTransaction BeginTransaction(IsolationLevel isolationLevel)
    {
        EnsureOpen();
        ValidateIsolationLevel(isolationLevel);
        ThrowIfTransactionPending();
        return TursoTransaction.Begin(this);
    }

    /// <inheritdoc cref="BeginTransaction()"/>
    public new ValueTask<TursoTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default)
        => BeginTransactionAsync(IsolationLevel.Unspecified, cancellationToken);

    /// <inheritdoc cref="BeginTransaction(IsolationLevel)"/>
    public new ValueTask<TursoTransaction> BeginTransactionAsync(
        IsolationLevel isolationLevel, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Beginning a transaction sends nothing (see TursoTransaction.Begin), so there is nothing to await.
        return ValueTask.FromResult(BeginTransaction(isolationLevel));
    }

    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
        => BeginTransaction(isolationLevel);

    protected override ValueTask<DbTransaction> BeginDbTransactionAsync(
        IsolationLevel isolationLevel, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<DbTransaction>(BeginTransaction(isolationLevel));
    }

    /// <summary>
    /// Begins a transaction that takes the write lock at once (<c>BEGIN IMMEDIATE</c>), for one that reads and then writes
    /// what depends on it. A transaction of <c>BeginTransaction</c> takes the lock at its first write, which fails with
    /// <c>SQLITE_BUSY</c> if another connection has written since its first read. This one cannot fail that way, but the
    /// other writers wait until it ends, so keep it short. It costs one request more.
    /// </summary>
    /// <exception cref="TursoException">
    /// The database refused it, for example with <c>SQLITE_BUSY</c>, because another connection holds the lock.
    /// No transaction is open then.
    /// </exception>
    public TursoTransaction BeginImmediateTransaction()
    {
        EnsureOpen();
        ThrowIfTransactionPending();
        return TursoTransaction.BeginImmediate(this);
    }

    /// <inheritdoc cref="BeginImmediateTransaction"/>
    public async Task<TursoTransaction> BeginImmediateTransactionAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureOpen();
        ThrowIfTransactionPending();
        return await TursoTransaction.BeginImmediateAsync(this, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Creates a command bound to this connection. Its transaction has to be assigned.</summary>
    public new TursoCommand CreateCommand() => new() { Connection = this };

    protected override DbCommand CreateDbCommand() => CreateCommand();

    /// <summary>Batches are supported: see <see cref="TursoBatch" />.</summary>
    public override bool CanCreateBatch => true;

    /// <summary>Creates a batch bound to this connection.</summary>
    protected override DbBatch CreateDbBatch()
        => new TursoBatch { Connection = this };

    /// <summary>The collections that <see cref="GetSchema(string, string[])"/> can read, with the number of their restrictions.</summary>
    public override DataTable GetSchema() => GetSchema(DbMetaDataCollectionNames.MetaDataCollections);

    /// <inheritdoc cref="GetSchema(string, string[])"/>
    public override DataTable GetSchema(string collectionName) => GetSchema(collectionName, []);

    /// <summary>
    /// Describes the database: <c>Tables</c>, <c>Columns</c>, <c>Indexes</c>, <c>IndexColumns</c> or <c>ForeignKeys</c>, each
    /// with one request to a server. The tables of the engine are left out. <c>MetaDataCollections</c> and
    /// <c>ReservedWords</c> ask nothing to the database and work on a closed connection too.
    /// </summary>
    /// <param name="collectionName">The name of the collection. The case does not matter.</param>
    /// <param name="restrictionValues">
    /// The values to look for, compared without case; <see langword="null"/> for any value. <c>Tables</c>: name, type
    /// (<c>table</c> or <c>view</c>). <c>Columns</c>: table, column. <c>Indexes</c> and <c>ForeignKeys</c>: table, name.
    /// <c>IndexColumns</c>: table, index, column.
    /// </param>
    /// <exception cref="ArgumentException">The collection does not exist, or it has fewer restrictions.</exception>
    /// <exception cref="InvalidOperationException">The connection is closed.</exception>
    public override DataTable GetSchema(string collectionName, string?[] restrictionValues)
        => TursoSchema.Get(this, collectionName, restrictionValues);

    /// <inheritdoc cref="GetSchema()"/>
    public override Task<DataTable> GetSchemaAsync(CancellationToken cancellationToken = default)
        => GetSchemaAsync(DbMetaDataCollectionNames.MetaDataCollections, cancellationToken);

    /// <inheritdoc cref="GetSchema(string, string[])"/>
    public override Task<DataTable> GetSchemaAsync(string collectionName, CancellationToken cancellationToken = default)
        => GetSchemaAsync(collectionName, [], cancellationToken);

    /// <inheritdoc cref="GetSchema(string, string[])"/>
    public override Task<DataTable> GetSchemaAsync(
        string collectionName, string?[] restrictionValues, CancellationToken cancellationToken = default)
        => TursoSchema.GetAsync(this, collectionName, restrictionValues, cancellationToken);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Close();
        }
        base.Dispose(disposing);
    }

    /// <summary>Closes the connection like <see cref="CloseAsync"/>, then releases it.</summary>
    public override async ValueTask DisposeAsync()
    {
        await CloseAsync().ConfigureAwait(false);

        // Runs Dispose, which finds the connection closed and sends nothing.
        await base.DisposeAsync().ConfigureAwait(false);
    }
}
