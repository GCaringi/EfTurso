#pragma warning disable EF1001, EF1002
using EfTurso.Client;
using EfTurso.TestInfrastructure;
using Microsoft.EntityFrameworkCore;

namespace EfTurso.FunctionalTests;

/// <summary>
/// The retrying strategy and non-idempotent writes inside a transaction (#5): the whole unit of work runs again, on
/// a fresh stream, and what the failed attempt wrote is not kept.
/// </summary>
[Collection("Cloud")]
public class TursoRetryTransactionTests
{
    private sealed class RetryContext : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseTurso(TursoTestTarget.ConnectionString, o => o.EnableRetryOnFailure(3, TimeSpan.FromMilliseconds(10)));
    }

    private static long Count(RetryContext context)
    {
        var connection = context.Database.GetDbConnection();
        connection.Open();
        try
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM \"RetryTx\"";
            return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        }
        finally
        {
            connection.Close();
        }
    }

    [TursoFact]
    public async Task A_transaction_that_fails_with_a_transient_error_is_rerun_and_written_once()
    {
        using var context = new RetryContext();
        context.Database.ExecuteSqlRaw("DROP TABLE IF EXISTS \"RetryTx\"");
        context.Database.ExecuteSqlRaw("CREATE TABLE \"RetryTx\" (\"Id\" INTEGER PRIMARY KEY AUTOINCREMENT, \"V\" TEXT NOT NULL)");
        try
        {
            var attempts = 0;
            var strategy = context.Database.CreateExecutionStrategy();

            await strategy.ExecuteAsync(async () =>
            {
                attempts++;
                await using var transaction = await context.Database.BeginTransactionAsync();
                await context.Database.ExecuteSqlRawAsync("INSERT INTO \"RetryTx\" (\"V\") VALUES ('once')");
                if (attempts == 1)
                {
                    // The connection is lost after the insert and before the commit.
                    throw new HranaException("Hrana HTTP 503: service unavailable", 503);
                }

                await transaction.CommitAsync();
            });

            Assert.Equal(2, attempts);
            Assert.Equal(1, Count(context));
        }
        finally
        {
            context.Database.ExecuteSqlRaw("DROP TABLE IF EXISTS \"RetryTx\"");
        }
    }

    [TursoFact]
    public async Task A_permanent_error_inside_the_transaction_is_not_retried_and_nothing_is_kept()
    {
        using var context = new RetryContext();
        context.Database.ExecuteSqlRaw("DROP TABLE IF EXISTS \"RetryTx\"");
        context.Database.ExecuteSqlRaw("CREATE TABLE \"RetryTx\" (\"Id\" INTEGER PRIMARY KEY AUTOINCREMENT, \"V\" TEXT NOT NULL)");
        try
        {
            var attempts = 0;
            var strategy = context.Database.CreateExecutionStrategy();

            await Assert.ThrowsAnyAsync<Exception>(() => strategy.ExecuteAsync(async () =>
            {
                attempts++;
                await using var transaction = await context.Database.BeginTransactionAsync();
                await context.Database.ExecuteSqlRawAsync("INSERT INTO \"RetryTx\" (\"V\") VALUES ('x')");
                await context.Database.ExecuteSqlRawAsync("INSERT INTO \"RetryTx\" (\"V\") VALUES (NULL)");
                await transaction.CommitAsync();
            }));

            Assert.Equal(1, attempts);
            Assert.Equal(0, Count(context));
        }
        finally
        {
            context.Database.ExecuteSqlRaw("DROP TABLE IF EXISTS \"RetryTx\"");
        }
    }
}
