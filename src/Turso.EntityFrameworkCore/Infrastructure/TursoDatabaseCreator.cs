using Microsoft.EntityFrameworkCore.Storage;

namespace Turso.EntityFrameworkCore.Infrastructure;

/// <summary>
/// Database creator for Turso/libSQL. Currently a minimal wrapper
/// that delegates to the Sqlite database creator since we inherit the
/// Sqlite migrations SQL generator.
///
/// TODO: Implement properly once the provider is wired up.
/// </summary>
public class TursoDatabaseCreator : IRelationalDatabaseCreator
{
    public bool CanConnect() => true;
    public bool Exists() => true;

    public bool HasTables()
    {
        // TODO: Query sqlite_master or equivalent via Hrana
        return false;
    }

    public void Create() { }
    public void Delete() { }

    public void CreateTables() { }

    public Task<bool> CanConnectAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(true);

    public Task<bool> ExistsAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(true);

    public Task<bool> HasTablesAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(false);

    public Task CreateAsync(CancellationToken cancellationToken = default)
    {
        Create();
        return Task.CompletedTask;
    }

    public Task DeleteAsync(CancellationToken cancellationToken = default)
    {
        Delete();
        return Task.CompletedTask;
    }

    public Task CreateTablesAsync(CancellationToken cancellationToken = default)
    {
        CreateTables();
        return Task.CompletedTask;
    }

    public bool EnsureCreated()
    {
        CreateTables();
        return true;
    }

    public Task<bool> EnsureCreatedAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(EnsureCreated());

    public bool EnsureDeleted()
    {
        Delete();
        return true;
    }

    public Task<bool> EnsureDeletedAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(EnsureDeleted());

    public string GenerateCreateScript() => string.Empty;
}
