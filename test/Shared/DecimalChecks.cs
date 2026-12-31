using System.Globalization;
using EfTurso.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace EfTurso.TestInfrastructure;

/// <summary>
/// Exact decimals (#280), the same checks on a file of each engine. What a query gives is compared with what C# computes from
/// the same values, digit by digit.
/// </summary>
internal static class DecimalChecks
{
    internal sealed class Amount
    {
        public int Id { get; set; }
        public int Kind { get; set; }
        public decimal Value { get; set; }
        public decimal? Other { get; set; }
    }

    internal sealed class Amounts(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Amount> Items => Set<Amount>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Amount>().Property(a => a.Id).ValueGeneratedNever();
    }

    // The first three are the same double, and so are the two big ones. As texts 9.5 comes after 10.25.
    private static readonly Amount[] Data =
    [
        new() { Id = 1, Kind = 1, Value = 0.1000000000000000000000000002m, Other = 3m },
        new() { Id = 2, Kind = 1, Value = 0.1000000000000000000000000001m, Other = null },
        new() { Id = 3, Kind = 1, Value = 0.1000000000000000000000000003m, Other = 0.7m },
        new() { Id = 4, Kind = 2, Value = 1234567890123456789012345678m, Other = 1.0000000000000000000000000001m },
        new() { Id = 5, Kind = 2, Value = 1234567890123456789012345677m, Other = -7m },
        new() { Id = 6, Kind = 3, Value = 10.25m, Other = 0m },
        new() { Id = 7, Kind = 3, Value = 9.5m, Other = 9.50m },
        new() { Id = 8, Kind = 3, Value = -20.10m, Other = 0.3m },
        new() { Id = 9, Kind = 4, Value = 9.5m, Other = null },
    ];

    /// <param name="configure">Uses the empty file of the test, with exact decimals or without.</param>
    /// <param name="useConnection">The same with exact decimals, on a connection of the application.</param>
    public static async Task RunAsync(
        Action<DbContextOptionsBuilder, bool> configure, Action<DbContextOptionsBuilder, TursoConnection> useConnection, TursoConnection connection)
    {
        // Texts are not numbers in every language: "1.5" is 15 where the point separates the thousands.
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("it-IT");
        try
        {
            using (var context = new Amounts(Options(b => configure(b, true))))
            {
                await context.Database.EnsureCreatedAsync();
                context.AddRange(Data);
                await context.SaveChangesAsync();
                context.ChangeTracker.Clear();

                Arithmetic(context);
                Comparisons(context);
                Aggregates(context);
                await UpdatesAsync(context);
                Errors(context);
            }

            await QueryCacheAsync(configure);
            SharedConnection(useConnection, connection);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    private static DbContextOptions Options(Action<DbContextOptionsBuilder> configure)
    {
        var builder = new DbContextOptionsBuilder<Amounts>();
        configure(builder);
        return builder.Options;
    }

    private static void Same<T>(Amounts context, Func<IQueryable<Amount>, IQueryable<T>> query)
    {
        var sql = query(context.Items.AsNoTracking());
        Assert.DoesNotContain("REAL", sql.ToQueryString(), StringComparison.Ordinal);
        Assert.Equal(query(Data.AsQueryable()).ToList(), sql.ToList());
    }

    private static void Arithmetic(Amounts context)
    {
        Same(context, items => items.OrderBy(a => a.Id).Where(a => a.Kind != 2).Select(a => a.Value * 3.0000000000000000000000000001m));
        Same(context, items => items.OrderBy(a => a.Id).Select(a => a.Value + 1m));
        Same(context, items => items.OrderBy(a => a.Id).Select(a => a.Value - 0.5m));
        Same(context, items => items.OrderBy(a => a.Id).Select(a => a.Value / 3m));
        Same(context, items => items.OrderBy(a => a.Id).Select(a => a.Value % 7m));
        Same(context, items => items.OrderBy(a => a.Id).Select(a => -a.Value));
        Same(context, items => items.OrderBy(a => a.Id).Select(a => a.Other + a.Value)); // NULL stays NULL
        Same(context, items => items.OrderBy(a => a.Id).Select(a => a.Kind * a.Value));

        // NULL, like the other divisions by zero in SQL. C# throws.
        Assert.Equal(
            (null, null),
            context.Items.Where(a => a.Id == 6).Select(a => new { D = a.Value / a.Other, M = a.Value % a.Other }).AsEnumerable()
                .Select(r => (r.D, r.M)).Single());
    }

    private static void Comparisons(Amounts context)
    {
        var limit = 0.1000000000000000000000000002m;
        var big = 1234567890123456789012345677m;
        Same(context, items => items.Where(a => a.Value > limit).OrderBy(a => a.Id).Select(a => a.Id));
        Same(context, items => items.Where(a => a.Value >= limit && a.Value <= big).OrderBy(a => a.Id).Select(a => a.Id));
        Same(context, items => items.Where(a => a.Value < limit).OrderBy(a => a.Id).Select(a => a.Id));
        Same(context, items => items.Where(a => a.Value == limit || a.Value == 9.500m).OrderBy(a => a.Id).Select(a => a.Id));
        Same(context, items => items.Where(a => a.Value + 1 == big + 1).OrderBy(a => a.Id).Select(a => a.Id));
        Same(context, items => items.Where(a => a.Value * 2 == 19m).OrderBy(a => a.Id).Select(a => a.Id));
        Same(context, items => items.Where(a => a.Value == a.Other).Select(a => a.Id));
        Same(context, items => items.Where(a => a.Value > a.Other).OrderBy(a => a.Id).Select(a => a.Id));

        Same(context, items => items.OrderBy(a => a.Value).ThenBy(a => a.Id).Select(a => a.Id));
        Same(context, items => items.OrderByDescending(a => a.Value * -1m).ThenBy(a => a.Id).Select(a => a.Id));
        Same(context, items => items.OrderBy(a => a.Other).ThenBy(a => a.Id).Select(a => a.Id));
        Same(context, items => items.Select(a => a.Value).Distinct().OrderBy(v => v));
        Same(context, items => items.OrderByDescending(a => a.Value).Select(a => a.Value).Take(2));
    }

    private static void Aggregates(Amounts context)
    {
        Same(context, items => items.GroupBy(a => a.Kind).OrderBy(g => g.Key).Select(g => new
        {
            g.Key,
            Sum = g.Sum(a => a.Value),
            Average = g.Average(a => a.Value),
            Min = g.Min(a => a.Value),
            Max = g.Max(a => a.Value),
            OtherAverage = g.Average(a => a.Other),
            OtherMin = g.Min(a => a.Other),
            OtherMax = g.Max(a => a.Other),
            Distinct = g.Select(a => a.Value).Distinct().Sum(),
            Computed = g.Sum(a => a.Value * 2m),
        }));
        Same(context, items => items.GroupBy(a => a.Kind).Where(g => g.Sum(a => a.Value) > 0.3000000000000000000000000005m)
            .OrderBy(g => g.Sum(a => a.Value)).ThenBy(g => g.Key).Select(g => g.Key));

        Assert.Equal(Data.Sum(a => a.Value), context.Items.Sum(a => a.Value));
        Assert.Equal(Data.Average(a => a.Value), context.Items.Average(a => a.Value));
        Assert.Equal(0m, context.Items.Where(a => a.Id < 0).Sum(a => a.Value));
        Assert.Null(context.Items.Where(a => a.Id < 0).Average(a => (decimal?)a.Value));
        Assert.Null(context.Items.Where(a => a.Id < 0).Max(a => (decimal?)a.Value));
    }

    private static async Task UpdatesAsync(Amounts context)
    {
        await using var transaction = await context.Database.BeginTransactionAsync();
        Assert.Equal(1, await context.Items.Where(a => a.Value < 0.1000000000000000000000000002m && a.Value > 0m)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Value, a => a.Value + 1m)));
        Assert.Equal(1.1000000000000000000000000001m, await context.Items.Where(a => a.Id == 2).Select(a => a.Value).SingleAsync());
        Assert.Equal(1, await context.Items.Where(a => a.Value > 1234567890123456789012345677m).ExecuteDeleteAsync());
        await transaction.RollbackAsync();
        Assert.Equal(Data.Length, await context.Items.CountAsync());
    }

    private static void Errors(Amounts context)
    {
        var error = Assert.Throws<TursoException>(() => context.Items.Select(a => a.Value * 1000m).ToList());
        Assert.IsType<OverflowException>(error.InnerException);
        Assert.Equal(Data.Length, context.Items.Count());
    }

    // One cache of the application for all the contexts: the two values of the option must not share a query.
    private static async Task QueryCacheAsync(Action<DbContextOptionsBuilder, bool> configure)
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        for (var i = 0; i < 2; i++)
        {
            foreach (var exact in new[] { true, false })
            {
                await using var context = new Amounts(Options(b =>
                {
                    configure(b, exact);
                    b.UseMemoryCache(cache);
                }));
                var limit = 0.1000000000000000000000000002m;
                Assert.Equal(exact ? 1 : 0, await context.Items.CountAsync(a => a.Kind == 1 && a.Value > limit));
                Assert.Equal(exact, await context.Items.Where(a => a.Kind == 1).SumAsync(a => a.Value) == 0.3000000000000000000000000006m);
            }
        }
    }

    // Two contexts on an open connection, the second one while the first one reads.
    private static void SharedConnection(Action<DbContextOptionsBuilder, TursoConnection> useConnection, TursoConnection connection)
    {
        connection.Open();
        using (var first = new Amounts(Options(b => useConnection(b, connection))))
        using (var second = new Amounts(Options(b => useConnection(b, connection))))
        {
            var rows = 0;
            foreach (var amount in first.Items.OrderBy(a => a.Value).Take(3).AsNoTracking())
            {
                rows++;
                Assert.Equal(Data.Count(a => a.Value >= amount.Value), second.Items.Count(a => a.Value >= amount.Value));
            }

            Assert.Equal(3, rows);
        }

        // They stay for the next open, which the contexts do not know about.
        connection.Close();
        using var third = new Amounts(Options(b => useConnection(b, connection)));
        Assert.Equal(Data.Max(a => a.Value), third.Items.Max(a => a.Value));
    }
}
