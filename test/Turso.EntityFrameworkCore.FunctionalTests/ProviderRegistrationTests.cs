using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Turso.Data;
using Turso.EntityFrameworkCore.Infrastructure;

namespace Turso.EntityFrameworkCore.FunctionalTests;

/// <summary>
/// Local (no-cloud) verification that the provider wires up correctly:
/// UseTurso registers the Turso options extension and the DI container resolves
/// the Turso connection and database creator without any network I/O.
/// </summary>
public class ProviderRegistrationTests
{
    private const string FakeConnectionString = "Server=https://example-db-org.turso.io;Token=fake-token";

    private sealed class BlogDbContext(DbContextOptions<BlogDbContext> options) : DbContext(options)
    {
        public DbSet<User> Users => Set<User>();
    }

    [Fact]
    public void UseTurso_Registers_TursoOptionsExtension()
    {
        var options = new DbContextOptionsBuilder<BlogDbContext>()
            .UseTurso(FakeConnectionString)
            .Options;

        var extension = options.FindExtension<TursoOptionsExtension>();
        Assert.NotNull(extension);
        Assert.Equal(FakeConnectionString, extension.ConnectionString);
    }

    [Fact]
    public void Provider_Services_Resolve_Without_Connecting()
    {
        var options = new DbContextOptionsBuilder<BlogDbContext>()
            .UseTurso(FakeConnectionString)
            .Options;

        using var db = new BlogDbContext(options);

        var connection = db.GetService<IRelationalConnection>();
        Assert.IsType<TursoRelationalConnection>(connection);

        var databaseCreator = db.GetService<IRelationalDatabaseCreator>();
        Assert.IsType<TursoDatabaseCreator>(databaseCreator);

        Assert.Equal("Turso.EntityFrameworkCore", db.Database.ProviderName);
    }

    [Fact]
    public void UseTurso_DbConnection_Rejects_Non_Turso_Connection()
    {
        using var sqliteConnection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");

        var ex = Assert.Throws<NotSupportedException>(
            () => new DbContextOptionsBuilder<BlogDbContext>().UseTurso(sqliteConnection));

        Assert.Contains("TursoConnection", ex.Message);
    }

    [Fact]
    public void TursoDatabaseCreator_Delete_Is_Not_Supported()
    {
        var options = new DbContextOptionsBuilder<BlogDbContext>()
            .UseTurso(FakeConnectionString)
            .Options;

        using var db = new BlogDbContext(options);
        var creator = db.GetService<IRelationalDatabaseCreator>();

        var ex = Assert.Throws<NotSupportedException>(() => creator.Delete());
        Assert.Contains("Turso Cloud", ex.Message);
    }
}
