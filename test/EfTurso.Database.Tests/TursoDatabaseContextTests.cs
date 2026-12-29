using EfTurso.Client;
using EfTurso.Database.Data;
using Microsoft.EntityFrameworkCore;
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
