using Microsoft.EntityFrameworkCore;
using Xunit;

namespace EfTurso.Tests;

/// <summary><c>UseTurso</c> on a SQLite file, without a server.</summary>
public sealed class SqliteFileContextTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("efturso-sqlite-").FullName;

    private string FilePath => Path.Combine(_folder, "app.db");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private sealed class Note
    {
        public int Id { get; set; }
        public required string Text { get; set; }
        public decimal Price { get; set; }
    }

    private sealed class Notes(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Note> Items => Set<Note>();
    }

    private Notes Create() => new(new DbContextOptionsBuilder().UseTurso($"Data Source={FilePath}").Options);

    [Fact]
    public async Task The_file_is_created_used_and_deleted()
    {
        await using var context = Create();
        Assert.False(await context.Database.CanConnectAsync());
        Assert.False(File.Exists(FilePath)); // asking does not create it

        Assert.True(await context.Database.EnsureCreatedAsync());
        Assert.False(await context.Database.EnsureCreatedAsync());
        Assert.Equal("wal", await context.Database.SqlQueryRaw<string>("SELECT journal_mode AS Value FROM pragma_journal_mode").SingleAsync());

        context.AddRange(new Note { Text = "one", Price = 1.5m }, new Note { Text = "two", Price = 10m });
        Assert.Equal(2, await context.SaveChangesAsync());

        await using (var other = Create())
        {
            Assert.Equal(["two", "one"], await other.Items.OrderByDescending(n => n.Price).Select(n => n.Text).ToListAsync());
        }

        Assert.True(await context.Database.EnsureDeletedAsync());
        Assert.Empty(Directory.GetFiles(_folder));
        Assert.False(await context.Database.EnsureDeletedAsync());
    }

    [Fact]
    public async Task A_transaction_that_is_not_committed_leaves_nothing()
    {
        await using var context = Create();
        await context.Database.EnsureCreatedAsync();
        await using (await context.Database.BeginTransactionAsync())
        {
            context.Add(new Note { Text = "lost" });
            await context.SaveChangesAsync();
        }

        Assert.Equal(0, await context.Items.CountAsync());
    }

    [Fact]
    public async Task A_connection_of_the_application_opens_a_file_too()
    {
        await using var connection = new EfTurso.Data.TursoSqliteDataSource("Data Source=:memory:").CreateConnection();
        await connection.OpenAsync();
        await using var context = new Notes(new DbContextOptionsBuilder().UseTurso(connection).Options);
        Assert.True(await context.Database.EnsureCreatedAsync());
        context.Add(new Note { Text = "kept while the connection is open" });
        await context.SaveChangesAsync();
        Assert.Equal(1, await context.Items.CountAsync());

        // Still open for the application, and empty.
        Assert.True(await context.Database.EnsureDeletedAsync());
        Assert.Equal(System.Data.ConnectionState.Open, connection.State);
        Assert.True(await context.Database.EnsureCreatedAsync());
        Assert.Equal(0, await context.Items.CountAsync());
    }

    [Fact]
    public async Task Saving_a_duplicate_names_the_entity_and_saves_nothing()
    {
        await using var context = Create();
        await context.Database.EnsureCreatedAsync();
        context.Add(new Note { Id = 1, Text = "first" });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var duplicate = new Note { Id = 1, Text = "again" };
        context.AddRange(new Note { Id = 5, Text = "other" }, duplicate);
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        Assert.Same(duplicate, Assert.Single(error.Entries).Entity);
        Assert.Equal("SQLITE_CONSTRAINT", Assert.IsType<EfTurso.Client.TursoException>(error.InnerException).SqliteCode);
        Assert.Equal(1, await context.Items.CountAsync());
    }

    // UseTurso adds the engine to a connection made with its constructor, which alone can only reach a server.
    [Fact]
    public async Task A_closed_connection_made_with_the_constructor_works_too()
    {
        await using var connection = new EfTurso.Client.TursoConnection($"Data Source={FilePath}");
        await using var context = new Notes(new DbContextOptionsBuilder().UseTurso(connection).Options);
        await context.Database.EnsureCreatedAsync();
        Assert.Equal(0, await context.Items.CountAsync());
    }
}
