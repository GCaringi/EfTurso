#pragma warning disable EF1001, EF1002
using EfTurso.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EfTurso.FunctionalTests;

/// <summary>
/// The migration lock (#13): its age is measured with the server clock, the stale timeout is
/// configurable, and a stale lock is taken over without an extra wait.
/// </summary>
[Collection("Cloud")]
public class TursoMigrationLockTests
{
    private sealed class LockContext(TimeSpan? timeout, TimeSpan? waitTimeout = null) : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseTurso(
                TursoTestTarget.ConnectionString,
                o =>
                {
                    if (timeout is { } t)
                    {
                        o.MigrationsLockTimeout(t);
                    }

                    if (waitTimeout is { } w)
                    {
                        o.MigrationsLockWaitTimeout(w);
                    }
                });
    }

    private static void ResetLockTable(LockContext context)
        => context.Database.ExecuteSqlRaw("DROP TABLE IF EXISTS \"__EFMigrationsLock\"");

    private static void SetLockTimestamp(LockContext context, string timestamp)
        => context.Database.ExecuteSqlRaw(
            $"INSERT OR REPLACE INTO \"__EFMigrationsLock\"(\"Id\", \"Timestamp\") VALUES(1, '{timestamp}')");

    private static IHistoryRepository History(LockContext context)
        => context.GetService<IHistoryRepository>();

    // The wait is cancelled and has ended when this returns. One left behind would go on asking for the lock every
    // second, and could take it from the next test.
    private static async Task AssertLockIsNotTakenAsync(LockContext context)
    {
        using var cancellation = new CancellationTokenSource();
        var waiting = History(context).AcquireDatabaseLockAsync(cancellation.Token);
        await Task.Delay(TimeSpan.FromSeconds(2.5));
        await cancellation.CancelAsync();

        // It was still waiting: no exception here would mean that it took the lock.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
    }

    [Fact]
    public void MigrationsLockTimeout_must_be_positive_and_is_stored()
    {
        var builder = new DbContextOptionsBuilder().UseTurso("Server=http://localhost:8080", o => o.MigrationsLockTimeout(TimeSpan.FromMinutes(30)));
        Assert.Equal(
            TimeSpan.FromMinutes(30),
            builder.Options.FindExtension<EfTurso.Infrastructure.TursoOptionsExtension>()!.MigrationsLockTimeout);

        Assert.Equal(
            EfTurso.Infrastructure.TursoOptionsExtension.DefaultMigrationsLockTimeout,
            new DbContextOptionsBuilder().UseTurso("Server=http://localhost:8080").Options
                .FindExtension<EfTurso.Infrastructure.TursoOptionsExtension>()!.MigrationsLockTimeout);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => new DbContextOptionsBuilder().UseTurso("Server=http://localhost:8080", o => o.MigrationsLockTimeout(TimeSpan.Zero)));
    }

    [TursoFact]
    public async Task A_live_lock_is_not_taken_over_and_is_acquired_once_released()
    {
        using var context = new LockContext(null);
        ResetLockTable(context);
        try
        {
            var first = await History(context).AcquireDatabaseLockAsync();

            using var second = new LockContext(null);
            var waiting = History(second).AcquireDatabaseLockAsync();

            await Task.Delay(TimeSpan.FromSeconds(2.5));
            Assert.False(waiting.IsCompleted, "A second migrator took a lock that is still held.");

            await first.DisposeAsync();
            await using var acquired = await waiting.WaitAsync(TimeSpan.FromSeconds(15));
        }
        finally
        {
            ResetLockTable(context);
        }
    }

    [TursoFact]
    public async Task A_stale_lock_is_taken_over_without_the_retry_delay()
    {
        using var context = new LockContext(TimeSpan.FromMinutes(5));
        ResetLockTable(context);
        try
        {
            await History(context).AcquireDatabaseLockAsync();
            context.Database.ExecuteSqlRaw("DELETE FROM \"__EFMigrationsLock\"");
            SetLockTimestamp(context, "2000-01-01T00:00:00.000Z");

            var started = DateTime.UtcNow;
            await using var lockHandle = await History(context).AcquireDatabaseLockAsync();

            Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(0.9), "The reclaim waited a full retry delay.");
        }
        finally
        {
            ResetLockTable(context);
        }
    }

    [TursoFact]
    public async Task A_lock_dated_in_the_future_is_never_stale_whatever_the_client_clock_says()
    {
        using var context = new LockContext(TimeSpan.FromSeconds(1));
        ResetLockTable(context);
        try
        {
            await History(context).AcquireDatabaseLockAsync();
            context.Database.ExecuteSqlRaw("DELETE FROM \"__EFMigrationsLock\"");
            SetLockTimestamp(context, "9999-01-01T00:00:00.000Z");

            await AssertLockIsNotTakenAsync(context);
        }
        finally
        {
            ResetLockTable(context);
        }
    }

    [TursoFact]
    public async Task The_configured_timeout_decides_when_a_lock_is_stale()
    {
        using var context = new LockContext(TimeSpan.FromSeconds(2));
        ResetLockTable(context);
        try
        {
            // Held by "another migrator" and never released: it becomes stale after ~2 s of server time.
            await History(context).AcquireDatabaseLockAsync();

            await using var taken = await History(context).AcquireDatabaseLockAsync().WaitAsync(TimeSpan.FromSeconds(20));
        }
        finally
        {
            ResetLockTable(context);
        }
    }

    [TursoFact]
    public async Task A_lock_younger_than_the_timeout_is_kept_with_a_long_timeout()
    {
        using var context = new LockContext(TimeSpan.FromMinutes(30));
        ResetLockTable(context);
        try
        {
            await History(context).AcquireDatabaseLockAsync();

            await AssertLockIsNotTakenAsync(context);
        }
        finally
        {
            ResetLockTable(context);
        }
    }

    [Fact]
    public void MigrationsLockWaitTimeout_has_a_default_accepts_infinite_and_rejects_zero()
    {
        Assert.Equal(
            EfTurso.Infrastructure.TursoOptionsExtension.DefaultMigrationsLockWaitTimeout,
            new DbContextOptionsBuilder().UseTurso("Server=http://localhost:8080").Options
                .FindExtension<EfTurso.Infrastructure.TursoOptionsExtension>()!.MigrationsLockWaitTimeout);

        var infinite = new DbContextOptionsBuilder()
            .UseTurso("Server=http://localhost:8080", o => o.MigrationsLockWaitTimeout(Timeout.InfiniteTimeSpan));
        Assert.Equal(
            Timeout.InfiniteTimeSpan,
            infinite.Options.FindExtension<EfTurso.Infrastructure.TursoOptionsExtension>()!.MigrationsLockWaitTimeout);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => new DbContextOptionsBuilder().UseTurso("Server=http://localhost:8080", o => o.MigrationsLockWaitTimeout(TimeSpan.Zero)));
    }

    [TursoFact]
    public async Task Waiting_for_a_live_lock_ends_with_a_TimeoutException_after_the_wait_limit()
    {
        using var holder = new LockContext(TimeSpan.FromMinutes(30));
        ResetLockTable(holder);
        try
        {
            await History(holder).AcquireDatabaseLockAsync();

            using var waiter = new LockContext(TimeSpan.FromMinutes(30), TimeSpan.FromSeconds(2));
            var started = DateTime.UtcNow;
            var ex = await Assert.ThrowsAsync<TimeoutException>(() => History(waiter).AcquireDatabaseLockAsync());

            Assert.InRange(DateTime.UtcNow - started, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(15));
            Assert.Contains("__EFMigrationsLock", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            ResetLockTable(holder);
        }
    }

    [TursoFact]
    public void The_synchronous_path_also_gives_up_after_the_wait_limit()
    {
        using var holder = new LockContext(TimeSpan.FromMinutes(30));
        ResetLockTable(holder);
        try
        {
            History(holder).AcquireDatabaseLock();

            using var waiter = new LockContext(TimeSpan.FromMinutes(30), TimeSpan.FromSeconds(2));
            Assert.Throws<TimeoutException>(() => History(waiter).AcquireDatabaseLock());
        }
        finally
        {
            ResetLockTable(holder);
        }
    }

    [TursoFact]
    public async Task A_stale_lock_is_still_taken_over_within_the_wait_limit()
    {
        using var context = new LockContext(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30));
        ResetLockTable(context);
        try
        {
            await History(context).AcquireDatabaseLockAsync();

            await using var taken = await History(context).AcquireDatabaseLockAsync().WaitAsync(TimeSpan.FromSeconds(20));
        }
        finally
        {
            ResetLockTable(context);
        }
    }
}
