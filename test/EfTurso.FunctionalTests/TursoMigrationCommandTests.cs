#pragma warning disable EF1001 // the operations behind dotnet ef are internal API

using System.Collections.Concurrent;
using EfTurso.Client;
using EfTurso.FunctionalTests.TestUtilities;
using EfTurso.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design.Internal;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace EfTurso.FunctionalTests;

/// <summary>The context that the commands find by name. The migration is compiled at run time, so it has to be public.</summary>
public class MigrationCommandContext : DbContext
{
    internal static readonly ConcurrentQueue<string> Commands = new();

    public DbSet<MigrationCommandItem> Items => Set<MigrationCommandItem>();

    // Nobody listens there: a command that works has used the connection string it was given.
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        => optionsBuilder.UseTurso("Server=http://localhost:1")
            .LogTo(Commands.Enqueue, [RelationalEventId.CommandExecuted]);
}

public class MigrationCommandItem
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public decimal Price { get; set; }
}

/// <summary>
/// What <c>dotnet ef</c> of EF Core 11 runs for <c>database update --add</c> and <c>database drop --connection</c>
/// (#166), without the command line in between.
/// </summary>
[Collection("Cloud")]
[Trait("Category", "CloudSmoke")]
public class TursoMigrationCommandTests
{
    // The startup assembly is one without an entry point: EF Core would run the one of the tests to look for a host.
    private static readonly System.Reflection.Assembly Startup = typeof(TursoConnection).Assembly;

    [TursoFact]
    public async Task Update_add_creates_and_applies_a_migration_under_the_lock()
    {
        await TursoTestStore.DropAllTablesAsync(TursoTestTarget.ConnectionString);
        var directory = Directory.CreateTempSubdirectory("efturso-migration-");
        MigrationCommandContext.Commands.Clear();
        try
        {
            var operations = new MigrationsOperations(
                new OperationReporter(null), typeof(MigrationCommandContext).Assembly, Startup, directory.FullName, "App", "C#", nullable: true, args: null);

            operations.AddAndApplyMigration("First", null, nameof(MigrationCommandContext), null, TursoTestTarget.ConnectionString);

            // The files are there, and none of them holds the connection string.
            var files = directory.GetFiles("*.cs", SearchOption.AllDirectories);
            Assert.Equal(3, files.Length);
            Assert.All(files, f => Assert.DoesNotContain(TursoTestTarget.ConnectionString, File.ReadAllText(f.FullName), StringComparison.OrdinalIgnoreCase));
            Assert.All(files, f => Assert.DoesNotContain("Server=", File.ReadAllText(f.FullName), StringComparison.OrdinalIgnoreCase));

            // The table was created while the lock was held, and the lock was released.
            var commands = MigrationCommandContext.Commands.ToList();
            var locked = commands.FindIndex(c => c.Contains("INSERT OR IGNORE INTO \"__EFMigrationsLock\"", StringComparison.Ordinal));
            var created = commands.FindIndex(c => c.Contains("CREATE TABLE \"Items\"", StringComparison.Ordinal));
            var released = commands.FindLastIndex(c => c.Contains("DELETE FROM \"__EFMigrationsLock\"", StringComparison.Ordinal));
            Assert.True(locked >= 0 && locked < created && created < released, string.Join(Environment.NewLine, commands));

            await using var connection = TestConnection.Create();
            await connection.OpenAsync();
            Assert.EndsWith("_First", (string?)await ScalarAsync(connection, "SELECT MigrationId FROM \"__EFMigrationsHistory\""), StringComparison.Ordinal);
            Assert.Equal(0L, await ScalarAsync(connection, "SELECT COUNT(*) FROM \"__EFMigrationsLock\""));
            Assert.Equal(0L, await ScalarAsync(connection, "SELECT COUNT(*) FROM \"Items\""));
        }
        finally
        {
            directory.Delete(recursive: true);
            await TursoTestStore.DropAllTablesAsync(TursoTestTarget.ConnectionString);
        }
    }

    [TursoFact]
    public void Drop_of_a_server_is_refused_with_what_to_do_instead()
    {
        if (TursoTestTarget.IsSqlite)
        {
            return; // the test below: a file can be deleted
        }

        var error = Assert.Throws<NotSupportedException>(
            () => CreateContextOperations().DropDatabase(nameof(MigrationCommandContext), TursoTestTarget.ConnectionString));

        Assert.Contains("dashboard or CLI", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Drop_deletes_a_local_file()
    {
        var path = Path.GetTempFileName();
        try
        {
            CreateContextOperations().DropDatabase(nameof(MigrationCommandContext), $"Data Source={path}");
            Assert.False(File.Exists(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static DbContextOperations CreateContextOperations()
        => new(new OperationReporter(null), typeof(MigrationCommandContext).Assembly, Startup, "", Path.GetTempPath(), "App", "C#", nullable: true, args: null);

    private static async Task<object?> ScalarAsync(TursoConnection connection, string sql)
    {
        await using var command = new TursoCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }
}
