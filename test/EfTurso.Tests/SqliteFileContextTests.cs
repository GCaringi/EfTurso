using System.Data.Common;
using EfTurso.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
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

    private sealed class Item
    {
        public Guid Id { get; set; }
        public DateTime Day { get; set; }
    }

    private class Items(DbContextOptions options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Item>();
    }

    // A type of its own, because EF Core keeps one model for each type of context.
    private sealed class BlobItems(DbContextOptions options) : Items(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Item>().Property(i => i.Id).HasConversion<byte[]>();
    }

    [Theory]
    [InlineData("Guid Format=Blob", "Guid Format")]
    [InlineData("DateTime Format=UnixSeconds", "DateTime Format")]
    [InlineData("DateTime Kind=Utc", "DateTime Kind")]
    public async Task A_format_that_EF_Core_does_not_know_is_refused(string option, string key)
    {
        await using var context = new Items(new DbContextOptionsBuilder().UseTurso($"Data Source=:memory:;{option}").Options);
        Assert.Contains($"'{key}'", Assert.Throws<NotSupportedException>(() => context.Database.EnsureCreated()).Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<NotSupportedException>(() => context.Set<Item>().ToListAsync());

        // An open connection of the application, and a string set later, are refused too.
        await using var connection = new EfTurso.Data.TursoSqliteDataSource($"Data Source=:memory:;{option}").CreateConnection();
        await connection.OpenAsync();
        await using var second = new Items(new DbContextOptionsBuilder().UseTurso(connection).Options);
        await Assert.ThrowsAsync<NotSupportedException>(() => second.Set<Item>().ToListAsync());
        await using var third = new Items(new DbContextOptionsBuilder().UseTurso("Data Source=:memory:").Options);
        third.Database.SetConnectionString($"Data Source=:memory:;{option}");
        await Assert.ThrowsAsync<NotSupportedException>(() => third.Set<Item>().ToListAsync());
    }

    private sealed class Functions(DbContextOptions options) : DbContext(options)
    {
        public static string Initials(string name) => throw new InvalidOperationException("Only for LINQ.");

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Person>();
            modelBuilder.HasDbFunction(() => Initials(default!)).HasName("initials");
        }
    }

    private sealed class Person
    {
        public int Id { get; set; }
        public required string Name { get; set; }
    }

    // As in the README: EF Core creates the connection, and opens and closes it for each operation.
    private sealed class AddFunctions : DbConnectionInterceptor
    {
        public override DbConnection ConnectionCreated(ConnectionCreatedEventData eventData, DbConnection result)
        {
            var connection = (TursoConnection)result;
            connection.CreateFunction("initials", (string name) => string.Concat(name.Split(' ').Select(word => word[0])), isDeterministic: true);
            connection.CreateCollation("BY_LENGTH", (x, y) => x.Length.CompareTo(y.Length));
            return result;
        }
    }

    [Fact]
    public async Task LINQ_calls_a_function_of_the_application()
    {
        var options = new DbContextOptionsBuilder().UseTurso($"Data Source={FilePath}").AddInterceptors(new AddFunctions()).Options;
        await using (var context = new Functions(options))
        {
            await context.Database.EnsureCreatedAsync();
            context.AddRange(new Person { Name = "Ada Lovelace" }, new Person { Name = "Alan Turing" }, new Person { Name = "Al" });
            await context.SaveChangesAsync();
        }

        await using var read = new Functions(options);
        Assert.Equal("Ada Lovelace", (await read.Set<Person>().SingleAsync(p => Functions.Initials(p.Name) == "AL")).Name);
        Assert.Equal(["AL", "AT", "A"], await read.Set<Person>().OrderBy(p => p.Id).Select(p => Functions.Initials(p.Name)).ToListAsync());
        Assert.Equal(
            ["Al", "Alan Turing", "Ada Lovelace"],
            await read.Set<Person>().OrderBy(p => EF.Functions.Collate(p.Name, "BY_LENGTH")).Select(p => p.Name).ToListAsync());
    }

    // What the message of the error suggests has to give the same bytes as the option.
    [Fact]
    public async Task A_converter_reads_what_ADO_NET_writes_with_Guid_Format_Blob()
    {
        var id = Guid.NewGuid();
        await using var context = new BlobItems(new DbContextOptionsBuilder().UseTurso($"Data Source={FilePath}").Options);
        await context.Database.EnsureCreatedAsync();
        await using (var connection = new EfTurso.Data.TursoSqliteDataSource($"Data Source={FilePath};Guid Format=Blob").CreateConnection())
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO \"Item\" (\"Id\", \"Day\") VALUES (@id, '2026-12-31')";
            command.Parameters.AddWithValue("@id", id);
            await command.ExecuteNonQueryAsync();
        }

        Assert.Equal(id, (await context.Set<Item>().SingleAsync(i => i.Id == id)).Id);
    }

    [Fact]
    public async Task The_other_options_work_with_EF_Core()
    {
        await using (var context = new Items(new DbContextOptionsBuilder().UseTurso($"Data Source={FilePath};Default Timeout=30;Foreign Keys=False").Options))
        {
            await context.Database.EnsureCreatedAsync();
            Assert.Equal(0, await context.Database.SqlQueryRaw<int>("SELECT foreign_keys AS Value FROM pragma_foreign_keys").SingleAsync());
        }

        await using var read = new Items(new DbContextOptionsBuilder().UseTurso($"Data Source={FilePath};Mode=ReadOnly").Options);
        Assert.Empty(await read.Set<Item>().ToListAsync());
        read.Add(new Item());
        await Assert.ThrowsAsync<DbUpdateException>(() => read.SaveChangesAsync());
        Assert.Contains("ReadOnly", Assert.Throws<InvalidOperationException>(() => read.Database.EnsureDeleted()).Message, StringComparison.Ordinal);
        Assert.True(File.Exists(FilePath));
    }

    [Fact]
    public async Task Decimals_can_be_exact()
    {
        await using var connection = new EfTurso.Data.TursoSqliteDataSource($"Data Source={FilePath}").CreateConnection();
        await DecimalChecks.RunAsync(
            (builder, exact) => builder.UseTurso($"Data Source={FilePath}", o => o.UseExactDecimals(exact)),
            (builder, shared) => builder.UseTurso(shared, o => o.UseExactDecimals()),
            (TursoConnection)connection);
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
