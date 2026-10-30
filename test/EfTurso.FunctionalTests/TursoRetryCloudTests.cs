using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using EfTurso.Data;
using EfTurso.TestInfrastructure;
using EfTurso.FunctionalTests.TestUtilities;
using EfTurso.Storage;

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
}
