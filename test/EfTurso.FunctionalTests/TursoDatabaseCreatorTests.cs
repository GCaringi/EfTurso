using EfTurso.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace EfTurso.FunctionalTests;

/// <summary>
/// The database creator against a real server (#37): the existence check and the table check, sync and async.
/// Tagged CloudSmoke so the release gate proves that Turso Cloud answers the probe and the table count the same way.
/// </summary>
[Collection("Cloud")]
[Trait("Category", "CloudSmoke")]
public class TursoDatabaseCreatorFunctionalTests
{
    private sealed class Ctx : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseTurso(TursoTestTarget.ConnectionString);
    }

    [TursoFact]
    public async Task The_database_exists_and_the_context_can_connect()
    {
        using var context = new Ctx();
        var creator = context.GetService<IRelationalDatabaseCreator>();

        Assert.True(creator.Exists());
        Assert.True(await creator.ExistsAsync());
        Assert.True(context.Database.CanConnect());
        Assert.True(await context.Database.CanConnectAsync());
    }

    // The table name is a generated GUID suffix, not user input.
#pragma warning disable EF1002
    [TursoFact]
    public async Task HasTables_sees_a_user_table_sync_and_async()
    {
        var table = "creator_probe_" + Guid.NewGuid().ToString("N")[..8];
        using var context = new Ctx();
        var creator = context.GetService<IRelationalDatabaseCreator>();
        context.Database.ExecuteSqlRaw($"CREATE TABLE {table} (id INTEGER)");
        try
        {
            Assert.True(creator.HasTables());
            Assert.True(await creator.HasTablesAsync());
        }
        finally
        {
            context.Database.ExecuteSqlRaw($"DROP TABLE IF EXISTS {table}");
        }
    }
#pragma warning restore EF1002
}
