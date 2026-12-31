using System.Data.Common;
using EfTurso.Client;
using EfTurso.Database.Data;
using EfTurso.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EfTurso.Database.Tests;

public class TursoDatabaseContextTests
{
    public class Blog
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public decimal Budget { get; set; }
        public List<Post> Posts { get; set; } = [];
    }

    public class Post
    {
        public int Id { get; set; }
        public int BlogId { get; set; }
        public string Title { get; set; } = "";
        public DateTime Written { get; set; }
    }

    public class BlogContext(DbContextOptions<BlogContext> options) : DbContext(options)
    {
        public DbSet<Blog> Blogs => Set<Blog>();
        public DbSet<Post> Posts => Set<Post>();
    }

    [DbContext(typeof(BlogContext))]
    [Migration("20261229000000_First")]
    public class First : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            ArgumentNullException.ThrowIfNull(migrationBuilder);
            migrationBuilder.CreateTable(
                "MigratedThings",
                table => new { Id = table.Column<int>(nullable: false).Annotation("Sqlite:Autoincrement", true) },
                constraints: table => table.PrimaryKey("PK_MigratedThings", x => x.Id));
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            ArgumentNullException.ThrowIfNull(migrationBuilder);
            migrationBuilder.DropTable("MigratedThings");
        }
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
        await using var context = new Items(new DbContextOptionsBuilder().UseTursoDatabase($"Data Source=:memory:;{option}").Options);
        Assert.Contains($"'{key}'", Assert.Throws<NotSupportedException>(() => context.Database.EnsureCreated()).Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<NotSupportedException>(() => context.Set<Item>().ToListAsync());

        // An open connection of the application, and a string set later, are refused too.
        await using var connection = new TursoDatabaseDataSource($"Data Source=:memory:;{option}").CreateConnection();
        await connection.OpenAsync();
        await using var second = new Items(new DbContextOptionsBuilder().UseTursoDatabase(connection).Options);
        await Assert.ThrowsAsync<NotSupportedException>(() => second.Set<Item>().ToListAsync());
        await using var third = new Items(new DbContextOptionsBuilder().UseTursoDatabase("Data Source=:memory:").Options);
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
        using var database = new TemporaryDatabase();
        var options = new DbContextOptionsBuilder().UseTursoDatabase(database.ConnectionString).AddInterceptors(new AddFunctions()).Options;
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
        using var database = new TemporaryDatabase();
        var id = Guid.NewGuid();
        await using var context = new BlobItems(new DbContextOptionsBuilder().UseTursoDatabase($"Data Source={database.FilePath}").Options);
        await context.Database.EnsureCreatedAsync();
        await using (var connection = new TursoDatabaseDataSource($"Data Source={database.FilePath};Guid Format=Blob").CreateConnection())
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
        using var database = new TemporaryDatabase();
        await using (var context = new Items(new DbContextOptionsBuilder().UseTursoDatabase($"Data Source={database.FilePath};Default Timeout=30;Foreign Keys=False").Options))
        {
            await context.Database.EnsureCreatedAsync();
            Assert.Equal(0, await context.Database.SqlQueryRaw<int>("SELECT foreign_keys AS Value FROM pragma_foreign_keys").SingleAsync());
        }

        await using var read = new Items(new DbContextOptionsBuilder().UseTursoDatabase($"Data Source={database.FilePath};Mode=ReadOnly").Options);
        Assert.Empty(await read.Set<Item>().ToListAsync());
        read.Add(new Item());
        await Assert.ThrowsAsync<DbUpdateException>(() => read.SaveChangesAsync());
        Assert.Contains("ReadOnly", Assert.Throws<InvalidOperationException>(() => read.Database.EnsureDeleted()).Message, StringComparison.Ordinal);
        Assert.True(File.Exists(database.FilePath));
    }

    private static BlogContext Create(TemporaryDatabase database, Action<EfTurso.Database.Infrastructure.TursoDbContextOptionsBuilder>? options = null)
        => new(new DbContextOptionsBuilder<BlogContext>().UseTursoDatabase(database.ConnectionString, options).Options);

    private static async Task SeedAsync(TemporaryDatabase database)
    {
        await using var context = Create(database);
        await context.Database.EnsureCreatedAsync();
        for (var b = 1; b <= 3; b++)
        {
            context.Blogs.Add(new Blog
            {
                Name = $"Blog {b}",
                Budget = b * 1.10m,
                Posts = [.. Enumerable.Range(1, 4).Select(p => new Post { Title = $"{b}.{p}", Written = new DateTime(2026, 12, p) })],
            });
        }

        Assert.Equal(15, await context.SaveChangesAsync());
    }

    [Fact]
    public async Task The_file_is_created_and_deleted()
    {
        using var database = new TemporaryDatabase();
        await using var context = Create(database);
        Assert.False(await context.Database.CanConnectAsync());
        Assert.False(File.Exists(database.FilePath)); // asking does not create it

        Assert.True(await context.Database.EnsureCreatedAsync());
        Assert.False(await context.Database.EnsureCreatedAsync());
        Assert.True(File.Exists(database.FilePath));

        Assert.True(await context.Database.EnsureDeletedAsync());
        Assert.False(await context.Database.EnsureDeletedAsync());
        Assert.Empty(Directory.GetFileSystemEntries(Path.GetDirectoryName(database.FilePath)!));
    }

    [Fact]
    public async Task Entities_are_saved_changed_and_deleted_with_what_depends_on_them()
    {
        using var database = new TemporaryDatabase();
        await SeedAsync(database);
        await using (var context = Create(database))
        {
            var blog = await context.Blogs.Include(b => b.Posts).SingleAsync(b => b.Name == "Blog 2");
            Assert.Equal(2.20m, blog.Budget);
            Assert.Equal(new DateTime(2026, 12, 3), blog.Posts.Single(p => p.Title == "2.3").Written);
            blog.Name = "changed";
            await context.SaveChangesAsync();
            await context.Blogs.Where(b => b.Name == "changed").ExecuteDeleteAsync();
        }

        await using var check = Create(database);
        Assert.Equal(["Blog 1", "Blog 3"], await check.Blogs.OrderBy(b => b.Id).Select(b => b.Name).ToListAsync());
        Assert.Equal(8, await check.Posts.CountAsync());
        Assert.Equal(4.4, (double)await check.Blogs.SumAsync(b => b.Budget), 6);
    }

    // With a plain LIMIT @p the engine returns nothing from the second blog on, without an error.
    [Theory]
    [InlineData(0, 2)]
    [InlineData(1, 2)]
    public async Task A_limit_in_a_subquery_counts_again_for_every_row(int skip, int take)
    {
        using var database = new TemporaryDatabase();
        await SeedAsync(database);
        await using var context = Create(database);

        var counts = context.Blogs.OrderBy(b => b.Id)
            .Select(b => context.Posts.Where(p => p.BlogId == b.Id).OrderBy(p => p.Id).Skip(skip).Take(take).Count());
        Assert.Contains("LIMIT (SELECT @", counts.ToQueryString(), StringComparison.Ordinal);
        Assert.Equal([2, 2, 2], await counts.ToListAsync());

        Assert.Equal(
            new[] { "Blog 2", "Blog 3" }.Skip(skip).ToList(),
            await context.Blogs.OrderBy(b => b.Id).Skip(1 + skip).Take(take).Select(b => b.Name).ToListAsync());
    }

    // Without the condition on the key the engine loses groups, without an error.
    [Fact]
    public async Task No_group_is_lost_when_a_subquery_filters_the_groups()
    {
        using var database = new TemporaryDatabase();
        await SeedAsync(database);
        await using var context = Create(database);

        var names = context.Posts.GroupBy(p => p.BlogId)
            .Where(g => context.Blogs.Where(b => b.Id == g.Key).Select(b => b.Id).FirstOrDefault() > 0)
            .Select(g => context.Blogs.Where(b => b.Id == g.Key).Select(b => b.Name).FirstOrDefault());
        Assert.Contains("HAVING", names.ToQueryString(), StringComparison.Ordinal);
        Assert.Equal(["Blog 1", "Blog 2", "Blog 3"], (await names.ToListAsync()).Order());
    }

    // The engine keeps the names of the tables in lower case: the history table must be found all the same.
    [Fact]
    public async Task Migrations_run_once()
    {
        using var database = new TemporaryDatabase();
        for (var i = 0; i < 2; i++)
        {
            await using var context = Create(database, o => o.MigrationsAssembly(typeof(First).Assembly.FullName));
            await context.Database.MigrateAsync();
            Assert.Equal(["20261229000000_First"], await context.Database.GetAppliedMigrationsAsync());
            Assert.Empty(await context.Database.GetPendingMigrationsAsync());
        }

        await using var last = Create(database);
        await last.GetService<IMigrator>().MigrateAsync("0");
        Assert.Empty(await last.Database.GetAppliedMigrationsAsync());
    }

    [Fact]
    public async Task A_database_in_memory_lives_on_the_connection_of_the_application()
    {
        await using var source = new TursoDatabaseDataSource("Data Source=:memory:");
        await using var connection = await source.OpenConnectionAsync();
        var options = new DbContextOptionsBuilder<BlogContext>().UseTursoDatabase(connection).Options;
        await using (var context = new BlogContext(options))
        {
            Assert.True(await context.Database.EnsureCreatedAsync());
            context.Add(new Blog { Name = "in memory" });
            await context.SaveChangesAsync();
        }

        await using var again = new BlogContext(options);
        Assert.Equal("in memory", (await again.Blogs.SingleAsync()).Name);
        Assert.True(await again.Database.EnsureDeletedAsync());
        Assert.True(await again.Database.EnsureCreatedAsync());
        Assert.Empty(await again.Blogs.ToListAsync());
    }

    [Fact]
    public async Task With_the_retry_strategy_no_update_of_parallel_writers_is_lost()
    {
        using var database = new TemporaryDatabase();
        await SeedAsync(database);
        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Task.Run(async () =>
        {
            for (var i = 0; i < 5; i++)
            {
                await using var context = Create(database, o => o.EnableRetryOnFailure(30, TimeSpan.FromMilliseconds(50)));
                await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    context.ChangeTracker.Clear();
                    await using var transaction = await context.Database.BeginTransactionAsync();
                    var blog = await context.Blogs.SingleAsync(b => b.Name == "Blog 1");
                    blog.Budget += 1;
                    await context.SaveChangesAsync();
                    await transaction.CommitAsync();
                });
            }
        })));

        await using var check = Create(database);
        Assert.Equal(16.10m, (await check.Blogs.SingleAsync(b => b.Name == "Blog 1")).Budget);
    }

    [Fact]
    public async Task A_failed_row_names_its_entity_and_saves_nothing()
    {
        using var database = new TemporaryDatabase();
        await SeedAsync(database);
        await using var context = Create(database);
        context.Add(new Post { BlogId = 1, Title = "good" });
        var orphan = new Post { BlogId = 99, Title = "orphan" };
        context.Add(orphan);

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        Assert.Equal("SQLITE_CONSTRAINT", Assert.IsType<TursoException>(error.InnerException).SqliteCode);
        Assert.Same(orphan, Assert.Single(error.Entries).Entity);
        Assert.Equal(12, await context.Posts.CountAsync());
    }

    [Fact]
    public async Task Decimals_can_be_exact()
    {
        using var database = new TemporaryDatabase();
        await using var connection = new TursoDatabaseDataSource(database.ConnectionString).CreateConnection();
        await DecimalChecks.RunAsync(
            (builder, exact) => builder.UseTursoDatabase(database.ConnectionString, o => o.UseExactDecimals(exact)),
            (builder, shared) => builder.UseTursoDatabase(shared, false, o => o.UseExactDecimals()),
            (TursoConnection)connection);
    }

    // Both providers in one application: each keeps its own SQL.
    [Fact]
    public void UseTurso_keeps_its_SQL()
    {
        using var database = new TemporaryDatabase();
        using var ours = Create(database);
        using var remote = new BlogContext(new DbContextOptionsBuilder<BlogContext>().UseTurso("Server=https://db.invalid").Options);
        var take = 2;
        Assert.Contains("LIMIT (SELECT @", ours.Blogs.Take(take).ToQueryString(), StringComparison.Ordinal);
        Assert.Contains("LIMIT @", remote.Blogs.Take(take).ToQueryString(), StringComparison.Ordinal);
    }
}
