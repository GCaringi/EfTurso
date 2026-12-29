using EfTurso.Client;
using EfTurso.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace EfTurso.FunctionalTests;

/// <summary>
/// A transaction that reads a value and writes what depends on it, while another connection writes the same row (#245).
/// Tagged CloudSmoke: who waits and who is refused is up to the server.
/// </summary>
[Collection("Cloud")]
[Trait("Category", "CloudSmoke")]
public class TursoConcurrentWriteTests
{
    private sealed class Stock
    {
        public int Id { get; set; }
        public int Quantity { get; set; }
    }

    private sealed class StockContext(bool retry) : DbContext
    {
        public DbSet<Stock> Stocks => Set<Stock>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseTurso(TursoTestTarget.ConnectionString, o =>
            {
                if (retry)
                {
                    o.EnableRetryOnFailure(3, TimeSpan.FromMilliseconds(100));
                }
            });

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Stock>().ToTable("concurrent_stock").Property(s => s.Id).ValueGeneratedNever();
    }

    private static async Task RunAsync(Func<Task> test)
    {
        await using var context = new StockContext(retry: false);
        await context.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS concurrent_stock");
        await context.Database.ExecuteSqlRawAsync("CREATE TABLE concurrent_stock (Id INTEGER PRIMARY KEY, Quantity INTEGER NOT NULL)");
        await context.Database.ExecuteSqlRawAsync("INSERT INTO concurrent_stock VALUES (1, 10)");
        try
        {
            await test();
        }
        finally
        {
            await context.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS concurrent_stock");
        }
    }

    private static async Task SellAsync(int quantity)
    {
        await using var other = new StockContext(retry: false);
        await other.Database.ExecuteSqlAsync($"UPDATE concurrent_stock SET Quantity = Quantity - {quantity}");
    }

    private static async Task<int> QuantityAsync()
    {
        await using var context = new StockContext(retry: false);
        return await context.Stocks.Select(s => s.Quantity).SingleAsync();
    }

    [TursoFact]
    public Task Without_the_retry_strategy_the_conflict_reaches_the_application_and_nothing_is_overwritten()
        => RunAsync(async () =>
        {
            await using var context = new StockContext(retry: false);
            await using (var transaction = await context.Database.BeginTransactionAsync())
            {
                var stock = await context.Stocks.SingleAsync();
                await SellAsync(3);
                stock.Quantity -= 1;

                var error = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
                Assert.Equal("SQLITE_BUSY", Assert.IsAssignableFrom<TursoException>(error.InnerException).SqliteCode);
            }

            Assert.Equal(7, await QuantityAsync());
        });

    [TursoFact]
    public Task The_retry_strategy_runs_the_transaction_again_with_the_new_value()
        => RunAsync(async () =>
        {
            await using var context = new StockContext(retry: true);
            var read = new List<int>();
            await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                context.ChangeTracker.Clear();
                await using var transaction = await context.Database.BeginTransactionAsync();
                var stock = await context.Stocks.SingleAsync();
                read.Add(stock.Quantity);
                if (read.Count == 1)
                {
                    await SellAsync(3);
                }

                stock.Quantity -= 1;
                await context.SaveChangesAsync();
                await transaction.CommitAsync();
            });

            Assert.Equal([10, 7], read);
            Assert.Equal(6, await QuantityAsync());
        });

    [TursoTheory]
    [InlineData(true)]
    [InlineData(false)]
    public Task An_immediate_transaction_makes_the_other_writer_wait(bool async)
        => RunAsync(async () =>
        {
            await using var context = new StockContext(retry: false);
            Task sale;
            using (IDbContextTransaction transaction = async
                ? await context.Database.BeginImmediateTransactionAsync()
                : context.Database.BeginImmediateTransaction())
            {
                var stock = await context.Stocks.SingleAsync();
                // A local file has no asynchronous wait: it would block this thread.
                sale = TursoTestTarget.IsSqlite ? Task.Run(() => SellAsync(3)) : SellAsync(3);
                Assert.NotSame(sale, await Task.WhenAny(sale, Task.Delay(TimeSpan.FromMilliseconds(500))));
                Assert.Equal(10, await QuantityAsync()); // reading outside a transaction does not wait

                stock.Quantity -= 1;
                await context.SaveChangesAsync();
                await transaction.CommitAsync();
            }

            await sale.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(6, await QuantityAsync());
        });
}
