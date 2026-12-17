using EfTurso.FunctionalTests.TestUtilities;
using EfTurso.Storage;
using EfTurso.TestInfrastructure;
using Microsoft.EntityFrameworkCore;

namespace EfTurso.FunctionalTests;

/// <summary>
/// Fase 6 DoD: retry on transient network errors against the real Turso Cloud. These tests prove
/// that <c>UseTurso(o =&gt; o.EnableRetryOnFailure())</c> wires <see cref="TursoRetryingExecutionStrategy"/>
/// into the provider and that a context configured with retries completes a full round trip
/// (EnsureCreated → SaveChanges → query) against Turso Cloud.
///
/// Gated by <c>[TursoFact]</c> (local sqld by default, Turso Cloud with TURSO_TEST_TARGET=cloud).
/// </summary>
[Collection("Cloud")]
[Trait("Category", "CloudSmoke")]
public class TursoRetryCloudTests
{
    private static string ConnectionString
        => TursoTestTarget.ConnectionString;

    private static BlogDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<BlogDbContext>()
            .UseTurso(ConnectionString, o => o.EnableRetryOnFailure())
            .Options;
        return new BlogDbContext(options);
    }

    [TursoFact]
    public async Task EnableRetryOnFailure_wires_the_retrying_strategy()
    {
        using var db = CreateContext();

        // The strategy created for the context must be the Turso retrying one, and it must report
        // that it retries on failure.
        var strategy = db.Database.CreateExecutionStrategy();

        Assert.IsType<TursoRetryingExecutionStrategy>(strategy);
        Assert.True(strategy.RetriesOnFailure);
    }

    [TursoFact]
    public async Task Retry_enabled_context_roundtrips_against_cloud()
    {
        using var db = CreateContext();
        try
        {
            await TursoTestStore.DropAllTablesAsync(ConnectionString);
            await db.Database.EnsureCreatedAsync();

            var user = new User { Name = "Ada Lovelace", Email = "ada@example.com" };
            db.Users.Add(user);
            await db.SaveChangesAsync();

            var found = await db.Users.FirstOrDefaultAsync(u => u.Id == user.Id);

            Assert.NotNull(found);
            Assert.Equal("Ada Lovelace", found.Name);
        }
        finally
        {
            await TursoTestStore.DropAllTablesAsync(ConnectionString);
        }
    }

    /// <summary>
    /// Turso Cloud rolls back a transaction that is idle for more than 10 seconds (#162). It answers the next request
    /// with SQLITE_BUSY at first and with a 404 ("stream not found") later on; the strategy has to run the transaction
    /// again in both cases, and nothing of the first attempt may be left.
    /// </summary>
    [TursoCloudTheory]
    [InlineData(12)]
    [InlineData(25)]
    public async Task A_transaction_rolled_back_for_inactivity_runs_again(int idleSeconds)
    {
        var table = "idle_transaction_" + Guid.NewGuid().ToString("N")[..8];
        await using var db = CreateContext();

        Task<int> ExecuteAsync(string sql) => db.Database.ExecuteSqlRawAsync(sql);

        await ExecuteAsync("CREATE TABLE " + table + " (attempt INTEGER NOT NULL)");
        try
        {
            var attempts = 0;
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                attempts++;
                var insert = "INSERT INTO " + table + " VALUES (" + attempts + ")";
                await using var transaction = await db.Database.BeginTransactionAsync();
                await ExecuteAsync(insert);
                if (attempts == 1)
                {
                    await Task.Delay(TimeSpan.FromSeconds(idleSeconds));
                }

                await ExecuteAsync(insert);
                await transaction.CommitAsync();
            });

            Assert.Equal(2, attempts);
            var query = "SELECT attempt AS Value FROM " + table;
            var rows = await db.Database.SqlQueryRaw<long>(query).ToListAsync();
            Assert.Equal([2L, 2L], rows);
        }
        finally
        {
            await ExecuteAsync("DROP TABLE IF EXISTS " + table);
        }
    }
}
