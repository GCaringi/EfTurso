using Microsoft.EntityFrameworkCore;

namespace EfTurso.Tests;

/// <summary>
/// The inherited Sqlite translation emits the CLR-backed aggregates <c>ef_sum</c>, <c>ef_avg</c>,
/// <c>ef_min</c> and <c>ef_max</c> for decimal aggregates. Turso Cloud cannot register user-defined
/// functions, so the SQL sent to the server must never contain an <c>ef_*</c> function (#7).
/// </summary>
public class TursoAggregateFunctionTranslationTests
{
    private sealed class Order
    {
        public int Id { get; set; }
        public int CustomerId { get; set; }
        public decimal Amount { get; set; }
        public decimal? Discount { get; set; }
        public double Weight { get; set; }
    }

    private sealed class ShopContext : DbContext
    {
        public DbSet<Order> Orders => Set<Order>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseTurso("Url=http://localhost:8080");
    }

    private static string Sql<T>(Func<ShopContext, IQueryable<T>> query)
    {
        using var context = new ShopContext();
        return query(context).ToQueryString();
    }

    private static void AssertNoEfFunction(string sql)
        => Assert.DoesNotContain("ef_", sql, StringComparison.Ordinal);

    [Fact]
    public void Decimal_Sum_in_GroupBy_does_not_use_ef_sum()
    {
        var sql = Sql(c => c.Orders.GroupBy(o => o.CustomerId).Select(g => new { g.Key, Total = g.Sum(o => o.Amount) }));

        AssertNoEfFunction(sql);
        Assert.Contains("SUM(", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Decimal_Average_in_GroupBy_does_not_use_ef_avg()
    {
        var sql = Sql(c => c.Orders.GroupBy(o => o.CustomerId).Select(g => new { g.Key, Avg = g.Average(o => o.Amount) }));

        AssertNoEfFunction(sql);
        Assert.Contains("AVG(", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Decimal_Min_and_Max_in_GroupBy_do_not_use_ef_min_or_ef_max()
    {
        var sql = Sql(c => c.Orders.GroupBy(o => o.CustomerId)
            .Select(g => new { g.Key, Lo = g.Min(o => o.Amount), Hi = g.Max(o => o.Amount) }));

        AssertNoEfFunction(sql);
        Assert.Contains("MIN(", sql, StringComparison.Ordinal);
        Assert.Contains("MAX(", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Decimal_Sum_without_grouping_does_not_use_ef_sum()
    {
        using var context = new ShopContext();
        var sql = context.Orders.GroupBy(o => 1).Select(g => g.Sum(o => o.Amount)).ToQueryString();

        AssertNoEfFunction(sql);
    }

    [Fact]
    public void Nullable_decimal_Sum_does_not_use_ef_sum()
    {
        var sql = Sql(c => c.Orders.GroupBy(o => o.CustomerId).Select(g => g.Sum(o => o.Discount)));

        AssertNoEfFunction(sql);
    }

    [Fact]
    public void Double_aggregates_are_left_untouched()
    {
        var sql = Sql(c => c.Orders.GroupBy(o => o.CustomerId).Select(g => g.Sum(o => o.Weight)));

        AssertNoEfFunction(sql);
        Assert.Contains("SUM(", sql, StringComparison.Ordinal);
    }
}
