using EfTurso.FunctionalTests.TestUtilities;
using EfTurso.TestInfrastructure;
using Microsoft.EntityFrameworkCore;

namespace EfTurso.FunctionalTests;

/// <summary>
/// Fase 3 DoD: the demo DbContext + EnsureCreated + a simple LINQ query work against a real
/// Turso Cloud database.
///
/// These tests are gated by <c>[TursoFact]</c> (local sqld by default, Turso Cloud with TURSO_TEST_TARGET=cloud).
/// They share a fixed schema and clean up after themselves by dropping all non-sqlite_* tables,
/// so EnsureCreated stays idempotent across runs.
/// </summary>
[Collection("Cloud")]
[Trait("Category", "CloudSmoke")]
public class TursoProviderCloudTests
{
    private static string ConnectionString
        => TursoTestTarget.ConnectionString;

    private static BlogDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<BlogDbContext>()
            .UseTurso(ConnectionString)
            .Options;
        return new BlogDbContext(options);
    }

    [TursoFact]
    public async Task EnsureCreated_Then_Include_FirstOrDefault_SmokeQuery_Works()
    {
        using var db = CreateContext();
        try
        {
            await TursoTestStore.DropAllTablesAsync(ConnectionString);
            await db.Database.EnsureCreatedAsync();

            var seed = new User
            {
                Name = "Ada Lovelace",
                Email = "ada@example.com",
                UserDetail = new UserDetail { Bio = "First programmer.", AvatarUrl = "https://example.com/ada.png" },
                Posts = [new Post { Title = "Hello Turso", Content = "First post via EF Core!", CreatedAt = DateTime.UtcNow }],
            };
            db.Users.Add(seed);
            await db.SaveChangesAsync();

            // Canonical smoke test: Include + FirstOrDefaultAsync with navigation properties.
            var user = await db.Users
                .Include(u => u.UserDetail)
                .FirstOrDefaultAsync(u => u.Id == seed.Id);

            Assert.NotNull(user);
            Assert.Equal("Ada Lovelace", user.Name);
            Assert.NotNull(user.UserDetail);
            Assert.Equal("First programmer.", user.UserDetail.Bio);
        }
        finally
        {
            await CleanupDatabaseAsync();
        }
    }

    [TursoFact]
    public async Task ExecuteSqlRaw_runs_a_script()
    {
        using var db = CreateContext();
        try
        {
            await TursoTestStore.DropAllTablesAsync(ConnectionString);

            // The script of the whole model, as "dotnet ef dbcontext script" writes it.
            var affected = await db.Database.ExecuteSqlRawAsync(db.Database.GenerateCreateScript());

            Assert.Equal(-1, affected);
            Assert.Empty(await db.Users.Include(u => u.Posts).ToListAsync());
        }
        finally
        {
            await CleanupDatabaseAsync();
        }
    }

    [TursoFact]
    public async Task SimpleSelect_Where_And_OrderBy_Work()
    {
        using var db = CreateContext();
        try
        {
            await TursoTestStore.DropAllTablesAsync(ConnectionString);
            await db.Database.EnsureCreatedAsync();

            var author = new User { Name = "Grace Hopper", Email = "grace@example.com" };
            db.Users.Add(author);
            await db.SaveChangesAsync();

            var now = DateTime.UtcNow;
            db.Posts.AddRange(
                new Post { AuthorId = author.Id, Title = "First", Content = "c1", CreatedAt = now.AddMinutes(-2) },
                new Post { AuthorId = author.Id, Title = "Second", Content = "c2", CreatedAt = now.AddMinutes(-1) },
                new Post { AuthorId = author.Id, Title = "Third", Content = "c3", CreatedAt = now });
            await db.SaveChangesAsync();

            var latest = await db.Posts
                .Where(p => p.AuthorId == author.Id)
                .OrderByDescending(p => p.CreatedAt)
                .Take(2)
                .Select(p => p.Title)
                .ToListAsync();

            Assert.Equal(["Third", "Second"], latest);

            var byTitle = await db.Posts.FirstOrDefaultAsync(p => p.Title == "First");
            Assert.NotNull(byTitle);
            Assert.Equal("c1", byTitle.Content);
        }
        finally
        {
            await CleanupDatabaseAsync();
        }
    }

    [TursoFact]
    public async Task SaveChanges_InsertAndUpdate_Persist_Across_Contexts()
    {
        var userId = 0;
        using (var db = CreateContext())
        {
            try
            {
                await TursoTestStore.DropAllTablesAsync(ConnectionString);
                await db.Database.EnsureCreatedAsync();

                var user = new User { Name = "Alan Turing", Email = "alan@example.com" };
                db.Users.Add(user);
                await db.SaveChangesAsync();
                userId = user.Id;

                user.Name = "Alan M. Turing";
                user.Posts.Add(new Post { Title = "Updated", Content = "content", CreatedAt = DateTime.UtcNow });
                await db.SaveChangesAsync();
            }
            finally
            {
                // Do not clean up yet — the second context must read the same data.
            }
        }

        try
        {
            using var db2 = CreateContext();
            var reloaded = await db2.Users
                .Include(u => u.Posts)
                .FirstOrDefaultAsync(u => u.Id == userId);

            Assert.NotNull(reloaded);
            Assert.Equal("Alan M. Turing", reloaded.Name);
            var post = Assert.Single(reloaded.Posts);
            Assert.Equal("Updated", post.Title);
        }
        finally
        {
            await CleanupDatabaseAsync();
        }
    }

    private static async Task CleanupDatabaseAsync()
        => await TursoTestStore.DropAllTablesAsync(ConnectionString);
}
