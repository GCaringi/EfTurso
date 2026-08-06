using Microsoft.EntityFrameworkCore;
using Turso.Data;

namespace Turso.EntityFrameworkCore.FunctionalTests;

// The sample project (Turso.Sample.Blog) declares its BlogDbContext and entities in the
// global namespace (Program.cs has no namespace), so alias them to reach the sample's types
// from this test class without colliding with the test project's own Blog model.
using SampleBlogDbContext = global::BlogDbContext;
using SampleUser = global::User;
using SampleUserDetail = global::UserDetail;
using SamplePost = global::Post;

/// <summary>
/// Fase 4 DoD: the sample's committed InitialCreate migration applies end-to-end against a real
/// Turso Cloud database — PK/FK/index are created in the schema (incl. <c>__EFMigrationsHistory</c>
/// bookkeeping) and a CRUD round-trip works on the migrated tables.
///
/// Gated by <see cref="CloudFactAttribute"/> (set TURSO_URL/TURSO_TOKEN); serialized with the
/// other cloud tests via <see cref="CloudCollection"/> because they share one physical database.
/// </summary>
[Collection("Cloud")]
public class MigrationsTests
{
    private static string ConnectionString
        => $"Server={Environment.GetEnvironmentVariable("TURSO_URL")};Token={Environment.GetEnvironmentVariable("TURSO_TOKEN")}";

    [CloudFact]
    public async Task ApplySampleMigration_Then_PkFkIndexAndCrud_Work()
    {
        await CleanupDatabaseAsync();

        try
        {
            var options = new DbContextOptionsBuilder<SampleBlogDbContext>()
                .UseTurso(ConnectionString)
                .Options;
            using var db = new SampleBlogDbContext(options);

            // 1) Apply the committed sample migration (InitialCreate) against Turso Cloud.
            await db.Database.MigrateAsync();

            // 2) __EFMigrationsHistory bookkeeping.
            var applied = await db.Database.GetAppliedMigrationsAsync();
            Assert.Contains("20260806174440_InitialCreate", applied);

            // 3) Tables exist.
            var tables = await GetTableNamesAsync();
            Assert.Contains("Users", tables);
            Assert.Contains("Posts", tables);
            Assert.Contains("UserDetails", tables);

            // 4) PK on Users.Id: INTEGER PRIMARY KEY AUTOINCREMENT (Sqlite:Autoincrement).
            var usersSql = await GetSchemaSqlAsync("Users");
            Assert.Contains("PRIMARY KEY", usersSql);
            Assert.Contains("AUTOINCREMENT", usersSql);

            // 5) FK on Posts.AuthorId -> Users.Id with cascade delete.
            var postsSql = await GetSchemaSqlAsync("Posts");
            Assert.Contains("FOREIGN KEY", postsSql);
            Assert.Contains("ON DELETE CASCADE", postsSql);

            // 6) Indexes: IX_Posts_CreatedAt + unique IX_UserDetails_UserId (1:1).
            Assert.True(await IndexExistsAsync("IX_Posts_CreatedAt"));
            Assert.True(await IndexExistsAsync("IX_UserDetails_UserId"));

            // 7) CRUD round-trip through the migrated schema.
            var user = new SampleUser { Name = "Grace Hopper", Email = "grace@example.com" };
            user.Posts.Add(new SamplePost { Title = "Migrated post", Content = "via migrations", CreatedAt = DateTime.UtcNow });
            db.Users.Add(user);
            await db.SaveChangesAsync();
            Assert.True(user.Id > 0);

            var reloaded = await db.Users
                .Include(u => u.Posts)
                .FirstOrDefaultAsync(u => u.Id == user.Id);
            Assert.NotNull(reloaded);
            var post = Assert.Single(reloaded.Posts);
            Assert.Equal("Migrated post", post.Title);

            post.Title = "Updated via EF";
            await db.SaveChangesAsync();

            db.Users.Remove(reloaded);
            await db.SaveChangesAsync();
            Assert.False(await db.Users.AnyAsync(u => u.Id == user.Id));
        }
        finally
        {
            await CleanupDatabaseAsync();
        }
    }

    private static async Task<List<string>> GetTableNamesAsync()
    {
        var names = new List<string>();
        await using var connection = new TursoConnection(ConnectionString);
        connection.Open();
        using var select = connection.CreateCommand();
        select.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%'";
        using var reader = select.ExecuteReader();
        while (reader.Read())
        {
            names.Add(reader.GetString(0));
        }
        return names;
    }

    private static async Task<string> GetSchemaSqlAsync(string table)
    {
        await using var connection = new TursoConnection(ConnectionString);
        connection.Open();
        using var select = connection.CreateCommand();
        select.CommandText = $"SELECT sql FROM sqlite_master WHERE type = 'table' AND name = '{table}'";
        var value = select.ExecuteScalar();
        return Assert.IsType<string>(value);
    }

    private static async Task<bool> IndexExistsAsync(string index)
    {
        await using var connection = new TursoConnection(ConnectionString);
        connection.Open();
        using var select = connection.CreateCommand();
        select.CommandText = $"SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = '{index}'";
        var count = select.ExecuteScalar();
        return Convert.ToInt64(count) > 0;
    }

    private static async Task CleanupDatabaseAsync()
    {
        await using var connection = new TursoConnection(ConnectionString);
        connection.Open();

        var tables = new List<string>();
        using (var select = connection.CreateCommand())
        {
            select.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%'";
            using var reader = select.ExecuteReader();
            while (reader.Read())
            {
                tables.Add(reader.GetString(0));
            }
        }

        foreach (var table in tables)
        {
            using var drop = connection.CreateCommand();
            drop.CommandText = $"DROP TABLE IF EXISTS \"{table}\"";
            drop.ExecuteNonQuery();
        }
    }
}
