using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace Turso.EntityFrameworkCore.Infrastructure;

/// <summary>
/// EF Core relational connection for Turso/libSQL.
///
/// This is the core replacement point: instead of using Microsoft.Data.Sqlite.SqliteConnection,
/// we use <c>Turso.Data.TursoConnection</c> which communicates via the Hrana protocol over HTTP.
///
/// All other Sqlite services (type mapping, SQL generation, query translation, migrations)
/// are inherited as-is from Microsoft.EntityFrameworkCore.Sqlite.
/// </summary>
public class TursoRelationalConnection : IRelationalConnection
{
    private readonly string _connectionString;
    private Turso.Data.TursoConnection? _connection;

    public TursoRelationalConnection(string connectionString)
    {
        _connectionString = connectionString;
    }

    public string ConnectionString
    {
        get => _connectionString;
        set => throw new NotSupportedException("ConnectionString cannot be changed after the connection is created.");
    }

    public DbConnection DbConnection
    {
        get => _connection!;
        set => throw new NotSupportedException("DbConnection cannot be set externally.");
    }

    public void SetDbConnection(DbConnection? connection, bool contextOwnsConnection)
        => throw new NotSupportedException();

    public DbContext? Context { get; set; }

    public Guid ConnectionId { get; set; } = Guid.NewGuid();

    public int? CommandTimeout { get; set; } = 30;

    public IDbContextTransaction? CurrentTransaction { get; set; }

    public bool IsMultipleActiveResultSetsEnabled => false;

    public bool IsRedeemed => _connection is not null;

    public bool Open(bool errorsExpected)
    {
        Open();
        return true;
    }

    public async Task<bool> OpenAsync(CancellationToken cancellationToken, bool errorsExpected)
    {
        await OpenAsync(cancellationToken);
        return true;
    }

    public bool Close()
    {
        _connection?.Close();
        return true;
    }

    public Task<bool> CloseAsync()
    {
        Close();
        return Task.FromResult(true);
    }

    public void Open()
    {
        _connection ??= new Turso.Data.TursoConnection(_connectionString);
        _connection.Open();
    }

    public Task OpenAsync(CancellationToken cancellationToken = default)
    {
        Open();
        return Task.CompletedTask;
    }

    public IRelationalCommand RentCommand()
        => throw new NotImplementedException("RentCommand is not yet implemented.");

    public void ReturnCommand(IRelationalCommand command)
        => throw new NotImplementedException("ReturnCommand is not yet implemented.");

    // IDbContextTransactionManager
    public IDbContextTransaction BeginTransaction()
        => throw new NotImplementedException("Transactions are not yet implemented.");

    public Task<IDbContextTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default)
        => throw new NotImplementedException("Transactions are not yet implemented.");

    public void CommitTransaction() => throw new NotImplementedException();

    public Task CommitTransactionAsync(CancellationToken cancellationToken = default)
        => throw new NotImplementedException("Transactions are not yet implemented.");

    public void RollbackTransaction() => throw new NotImplementedException();

    public Task RollbackTransactionAsync(CancellationToken cancellationToken = default)
        => throw new NotImplementedException("Transactions are not yet implemented.");

    // IRelationalTransactionManager
    public IDbContextTransaction BeginTransaction(IsolationLevel isolationLevel)
        => throw new NotImplementedException("Transactions are not yet implemented.");

    public Task<IDbContextTransaction> BeginTransactionAsync(IsolationLevel isolationLevel, CancellationToken cancellationToken = default)
        => throw new NotImplementedException("Transactions are not yet implemented.");

    public IDbContextTransaction? UseTransaction(DbTransaction? transaction)
        => throw new NotImplementedException("UseTransaction is not yet implemented.");

    public IDbContextTransaction? UseTransaction(DbTransaction? transaction, Guid transactionId)
        => throw new NotImplementedException("UseTransaction is not yet implemented.");

    public Task<IDbContextTransaction?> UseTransactionAsync(DbTransaction? transaction, CancellationToken cancellationToken = default)
        => throw new NotImplementedException("UseTransaction is not yet implemented.");

    public Task<IDbContextTransaction?> UseTransactionAsync(DbTransaction? transaction, Guid transactionId, CancellationToken cancellationToken = default)
        => throw new NotImplementedException("UseTransaction is not yet implemented.");

    // IResettableService
    public void ResetState() => Dispose();

    public Task ResetStateAsync(CancellationToken cancellationToken = default)
    {
        Dispose();
        return Task.CompletedTask;
    }

    // IRelationalConnection explicit
    public Task<IRelationalConnection> CloneAsync(CancellationToken cancellationToken = default)
    {
        var clone = new TursoRelationalConnection(_connectionString);
        return Task.FromResult<IRelationalConnection>(clone);
    }

    public void Dispose()
    {
        _connection?.Dispose();
        _connection = null;
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
