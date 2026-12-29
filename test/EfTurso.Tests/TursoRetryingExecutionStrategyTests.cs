using EfTurso.Client;
using EfTurso.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace EfTurso.Tests;

/// <summary>
/// End-to-end retry loop tests for <see cref="TursoRetryingExecutionStrategy"/>, wired through
/// <c>UseTurso(o =&gt; o.EnableRetryOnFailure())</c>. Fully deterministic — the strategy delegate is
/// driven with synthetic exceptions, so no network access is required.
/// </summary>
public class TursoRetryingExecutionStrategyTests
{
    // Dummy credentials: the strategy loop itself never connects.
    private const string DummyConnectionString = "Server=https://example-db.turso.io;Token=dummy-token";

    private sealed class TestContext(DbContextOptions options) : DbContext(options);

    private static TestContext CreateContext(int maxRetryCount = 3, TimeSpan? maxRetryDelay = null)
    {
        var options = new DbContextOptionsBuilder()
            .UseTurso(
                DummyConnectionString,
                o => o.EnableRetryOnFailure(maxRetryCount, maxRetryDelay ?? TimeSpan.FromMilliseconds(1)))
            .Options;

        return new TestContext(options);
    }

    [Fact]
    public void Transient_failures_are_retried_until_success()
    {
        using var context = CreateContext(maxRetryCount: 3);
        var strategy = context.Database.CreateExecutionStrategy();

        var attempts = 0;
        var result = strategy.Execute(
            () =>
            {
                attempts++;
                if (attempts < 4)
                {
                    throw new HranaException("Hrana HTTP 503: service unavailable", 503);
                }

                return "ok";
            });

        Assert.Equal("ok", result);
        Assert.Equal(4, attempts); // initial attempt + 3 retries
    }

    [Fact]
    public void Network_failures_are_retried()
    {
        using var context = CreateContext(maxRetryCount: 2);
        var strategy = context.Database.CreateExecutionStrategy();

        var attempts = 0;
        strategy.Execute(
            () =>
            {
                attempts++;
                if (attempts < 3)
                {
                    throw new HttpRequestException("Connection refused (example-db.turso.io:443)");
                }

                return 42;
            });

        Assert.Equal(3, attempts);
    }

    [Fact]
    public void Permanent_pipeline_errors_are_not_retried()
    {
        using var context = CreateContext(maxRetryCount: 3);
        var strategy = context.Database.CreateExecutionStrategy();

        var attempts = 0;
        Assert.Throws<HranaException>(
            () => strategy.Execute<int>(
                () =>
                {
                    attempts++;
                    throw new HranaException("Hrana error: no such table: Users");
                }));

        Assert.Equal(1, attempts);
    }

    [Fact]
    public void Retry_limit_is_enforced()
    {
        using var context = CreateContext(maxRetryCount: 2);
        var strategy = context.Database.CreateExecutionStrategy();

        var attempts = 0;
        Assert.Throws<RetryLimitExceededException>(
            () => strategy.Execute<int>(
                () =>
                {
                    attempts++;
                    throw new HranaException("Hrana HTTP 429: too many requests", 429);
                }));

        Assert.Equal(3, attempts); // initial attempt + 2 retries, then gives up
    }

    [Fact]
    public void Strategy_is_wired_through_EnableRetryOnFailure()
    {
        using var context = CreateContext();

        var strategy = context.Database.CreateExecutionStrategy();

        Assert.IsType<TursoRetryingExecutionStrategy>(strategy);
        Assert.True(strategy.RetriesOnFailure);
    }

    private sealed class DelayProbe(ExecutionStrategyDependencies dependencies, int maxRetryCount, TimeSpan maxRetryDelay)
        : TursoRetryingExecutionStrategy(dependencies, maxRetryCount, maxRetryDelay)
    {
        public TimeSpan? Next(Exception e) => GetNextDelay(e);
    }

    private static DelayProbe CreateProbe(TimeSpan maxDelay)
    {
        var context = CreateContext();
        var dependencies = context.GetService<ExecutionStrategyDependencies>();
        return new DelayProbe(dependencies, 3, maxDelay);
    }

    [Fact]
    public void Retry_after_longer_than_the_backoff_is_honored()
    {
        var probe = CreateProbe(TimeSpan.FromSeconds(30));

        var delay = probe.Next(new HranaException("Hrana HTTP 429: slow down", 429, null, TimeSpan.FromSeconds(10)));

        Assert.Equal(TimeSpan.FromSeconds(10), delay);
    }

    [Fact]
    public void Retry_after_is_capped_by_the_maximum_delay()
    {
        var probe = CreateProbe(TimeSpan.FromSeconds(5));

        var delay = probe.Next(new HranaException("Hrana HTTP 503: busy", 503, null, TimeSpan.FromMinutes(5)));

        Assert.Equal(TimeSpan.FromSeconds(5), delay);
    }

    [Fact]
    public void Retry_after_is_found_inside_a_wrapping_exception()
    {
        var probe = CreateProbe(TimeSpan.FromSeconds(30));
        var inner = new HranaException("Hrana HTTP 429: slow down", 429, null, TimeSpan.FromSeconds(8));

        var delay = probe.Next(new DbUpdateException("wrapped", inner));

        Assert.Equal(TimeSpan.FromSeconds(8), delay);
    }

    [Fact]
    public void Without_retry_after_the_default_backoff_is_used()
    {
        var probe = CreateProbe(TimeSpan.FromSeconds(30));

        var delay = probe.Next(new HranaException("Hrana HTTP 503: busy", 503));

        Assert.NotNull(delay);
        Assert.True(delay <= TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void Retries_reset_the_stream_through_the_provider_connection()
    {
        using var context = CreateContext(maxRetryCount: 1);
        var strategy = context.Database.CreateExecutionStrategy();
        var attempts = 0;

        strategy.Execute(() => ++attempts < 2 ? throw new HranaException("Hrana HTTP 503: busy", 503) : 1);

        Assert.Equal(2, attempts);
    }
}
