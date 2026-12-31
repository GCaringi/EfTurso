using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

#if TURSO_DATABASE
namespace EfTurso.Database.Infrastructure;
#else
namespace EfTurso.Infrastructure;
#endif

/// <summary>
/// EF Core relational connection for Turso/libSQL.
///
/// This is the single replacement point of the provider: instead of
/// hand-rolling <see cref="IRelationalConnection"/> (command management, transactions,
/// connection lifecycle, ambient transactions), we inherit all of that from
/// <see cref="RelationalConnection"/> and only override <see cref="CreateDbConnection"/> to
/// return a <see cref="TursoConnection"/> (Hrana protocol over HTTP, or a local SQLite file).
/// </summary>
public class TursoRelationalConnection : RelationalConnection, ITursoRelationalConnection
{
    // Set while BeginImmediateTransaction runs, so that the transaction EF Core begins in it is an immediate one. This
    // keeps what EF Core does around it: logging, interceptors and the check for a transaction already open.
    private bool _immediate;

    private readonly bool _exactDecimals;

    /// <summary>
    /// Creates a new Turso relational connection.
    /// </summary>
    /// <param name="dependencies">Parameter object containing dependencies for this service.</param>
    public TursoRelationalConnection(RelationalConnectionDependencies dependencies)
        : base(dependencies)
    {
        var options = RelationalOptionsExtension.Extract(dependencies.ContextOptions);
        _exactDecimals = options is TursoOptionsExtension { ExactDecimals: true };
        if (options?.Connection is { } connection)
        {
            TursoConnectionGuard.Require(connection);
        }
    }

    // Here and not in the constructor: the connection and its string can change later, and every command opens it first.
    /// <inheritdoc />
    public override bool Open(bool errorsExpected = false)
    {
        Prepare();
        return base.Open(errorsExpected);
    }

    /// <inheritdoc />
    public override Task<bool> OpenAsync(CancellationToken cancellationToken, bool errorsExpected = false)
    {
        Prepare();
        return base.OpenAsync(cancellationToken, errorsExpected);
    }

    private void Prepare()
    {
        TursoConnectionGuard.RequireDefaultFormats(DbConnection);
        if (_exactDecimals)
        {
            DecimalFunctions.Register(DbConnection);
        }
    }

    /// <inheritdoc />
    public virtual void ResetStream()
        => (DbConnection as TursoConnection)?.ResetStream();

    /// <inheritdoc />
    public virtual IDbContextTransaction BeginImmediateTransaction()
    {
        _immediate = true;
        try
        {
            return BeginTransaction();
        }
        finally
        {
            _immediate = false;
        }
    }

    /// <inheritdoc />
    public virtual async Task<IDbContextTransaction> BeginImmediateTransactionAsync(CancellationToken cancellationToken = default)
    {
        _immediate = true;
        try
        {
            return await BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _immediate = false;
        }
    }

    /// <inheritdoc />
    protected override DbTransaction ConnectionBeginTransaction(IsolationLevel isolationLevel)
    {
        if (!_immediate)
        {
            return base.ConnectionBeginTransaction(isolationLevel);
        }

        try
        {
            return ((TursoConnection)DbConnection).BeginImmediateTransaction();
        }
        catch
        {
            Close(); // EF Core has just opened it for the transaction, and only closes it with one
            throw;
        }
    }

    /// <inheritdoc />
    protected override async ValueTask<DbTransaction> ConnectionBeginTransactionAsync(
        IsolationLevel isolationLevel, CancellationToken cancellationToken = default)
    {
        if (!_immediate)
        {
            return await base.ConnectionBeginTransactionAsync(isolationLevel, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            return await ((TursoConnection)DbConnection).BeginImmediateTransactionAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await CloseAsync().ConfigureAwait(false); // see ConnectionBeginTransaction
            throw;
        }
    }

    /// <inheritdoc />
    protected override DbConnection CreateDbConnection()
    {
        var factory = RelationalOptionsExtension.Extract(Dependencies.ContextOptions) is TursoOptionsExtension { HttpClientFactory: { } create }
            ? create
            : null;
        var connection = new TursoConnection(GetValidatedConnectionString(), ProviderEngine.Instance);
        if (factory is not null)
        {
            connection.HttpClient = factory();
        }

        return connection;
    }
}
