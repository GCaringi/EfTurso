using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Microsoft.EntityFrameworkCore;

namespace EfTurso.Tests;

/// <summary>
/// Turso Cloud has no user-defined functions, so no <c>ef_*</c> function of the Sqlite provider may reach
/// the server (#34). One test lists the functions the Sqlite provider knows about, so a new one in a later
/// EF Core patch fails here; the others check that each shape that emits one is rewritten, wherever the
/// function is nested in the query.
/// </summary>
public class TursoDecimalRewriteCoverageTests
{
    private sealed class Item
    {
        public int Id { get; set; }
        public int GroupId { get; set; }
        public decimal Price { get; set; }
        public decimal Quantity { get; set; }
        public decimal? Discount { get; set; }
        public ICollection<Line> Lines { get; set; } = [];
    }

    private sealed class Line
    {
        public int Id { get; set; }
        public int ItemId { get; set; }
        public decimal Amount { get; set; }
    }

    private sealed class ShopContext : DbContext
    {
        public DbSet<Item> Items => Set<Item>();
        public DbSet<Line> Lines => Set<Line>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseTurso("Server=http://localhost:8080");
    }

    /// <summary>Every <c>ef_*</c> function the provider handles, either by rewriting it or in the SQL generator.</summary>
    private static readonly string[] HandledFunctions =
    [
        "ef_add", "ef_avg", "ef_compare", "ef_divide", "ef_max", "ef_min", "ef_mod", "ef_multiply", "ef_negate", "ef_sum",
        "EF_DECIMAL" // a collation
    ];

    private static string Sql(Func<ShopContext, IQueryable> query)
    {
        using var context = new ShopContext();
        return query(context).ToQueryString();
    }

    // Whatever the case: the collation of the Sqlite provider is EF_DECIMAL (#243).
    private static void AssertNoEfFunction(string sql)
        => Assert.DoesNotContain("ef_", sql, StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void Equality_of_an_arithmetic_result_casts_the_other_side_to_real()
    {
        var sql = Sql(c => c.Items.Where(i => i.Price * i.Quantity == 10m));
        AssertNoEfFunction(sql);
        Assert.Contains("= CAST('10.0' AS REAL)", sql, StringComparison.Ordinal);

        sql = Sql(c => c.Items.Where(i => i.Price + i.Quantity != 1.5m));
        AssertNoEfFunction(sql);
        Assert.Contains("<> CAST('1.5' AS REAL)", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Equality_of_an_arithmetic_result_with_a_parameter_or_a_column_is_cast_to_real()
    {
        var expected = 4m;
        var sql = Sql(c => c.Items.Where(i => i.Price * i.Quantity == expected));
        AssertNoEfFunction(sql);
        Assert.Contains("= CAST(@", sql, StringComparison.Ordinal);

        sql = Sql(c => c.Items.Where(i => i.Price * i.Quantity == i.Discount));
        AssertNoEfFunction(sql);
        Assert.Contains("CAST(\"i\".\"Discount\" AS REAL)", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Equality_without_arithmetic_is_left_alone()
    {
        var sql = Sql(c => c.Items.Where(i => i.Price == 10m));
        Assert.DoesNotContain("CAST(", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void The_Sqlite_provider_knows_no_ef_function_that_is_not_handled()
    {
        var assembly = typeof(Microsoft.EntityFrameworkCore.SqliteDbContextOptionsBuilderExtensions).Assembly;
        using var stream = File.OpenRead(assembly.Location);
        using var pe = new PEReader(stream);
        var reader = pe.GetMetadataReader();

        var names = new SortedSet<string>(StringComparer.Ordinal);
        for (var handle = reader.GetNextHandle(MetadataTokens.UserStringHandle(0)); !handle.IsNil; handle = reader.GetNextHandle(handle))
        {
            var text = reader.GetUserString(handle);
            // "ef_temp_" is a prefix of temporary table names, not a function.
            if (text.StartsWith("ef_", StringComparison.OrdinalIgnoreCase) && text != "ef_temp_" && !text.Contains(' ', StringComparison.Ordinal))
            {
                names.Add(text);
            }
        }

        Assert.NotEmpty(names);
        Assert.Empty(names.Except(HandledFunctions));
    }

    [Fact]
    public void Arithmetic_in_a_projection_is_rewritten()
        => AssertNoEfFunction(Sql(c => c.Items.Select(i => new
        {
            Sum = i.Price + i.Quantity,
            Diff = i.Price - i.Quantity,
            Product = i.Price * i.Quantity,
            Quotient = i.Price / i.Quantity,
            Remainder = i.Price % i.Quantity,
            Negated = -i.Price
        })));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Ordered_comparisons_are_rewritten(int operatorIndex)
    {
        var sql = operatorIndex switch
        {
            0 => Sql(c => c.Items.Where(i => i.Price > i.Quantity)),
            1 => Sql(c => c.Items.Where(i => i.Price >= 10m)),
            2 => Sql(c => c.Items.Where(i => i.Price < i.Quantity)),
            _ => Sql(c => c.Items.Where(i => i.Discount <= 10m))
        };

        AssertNoEfFunction(sql);
    }

    [Fact]
    public void A_function_nested_in_a_CASE_is_rewritten()
        => AssertNoEfFunction(Sql(c => c.Items.Select(i => i.Price > 10m ? i.Price * i.Quantity : -i.Price)));

    [Fact]
    public void A_function_nested_in_a_subquery_is_rewritten()
        => AssertNoEfFunction(Sql(c => c.Items.Where(i => c.Lines.Where(l => l.ItemId == i.Id).Any(l => l.Amount * 2m > i.Price))));

    [Fact]
    public void A_function_in_a_join_or_ordering_is_rewritten()
        => AssertNoEfFunction(Sql(c => c.Items
            .Join(c.Lines, i => i.Id, l => l.ItemId, (i, l) => new { i, l })
            .Where(x => x.i.Price + x.l.Amount > 5m)
            .OrderBy(x => x.i.Price * x.l.Amount)));

    [Fact]
    public void A_function_in_a_correlated_aggregate_is_rewritten()
        => AssertNoEfFunction(Sql(c => c.Items.Select(i => i.Lines.Sum(l => l.Amount * 2m))));

    [Fact]
    public void Aggregates_in_every_position_are_rewritten()
        => AssertNoEfFunction(Sql(c => c.Items
            .GroupBy(i => i.GroupId)
            .Where(g => g.Sum(i => i.Price) > 5m)
            .OrderBy(g => g.Average(i => i.Price))
            .Select(g => new { g.Key, Lo = g.Min(i => i.Price), Hi = g.Max(i => i.Quantity), Total = g.Sum(i => i.Price * i.Quantity) })));

    [Fact]
    public void Ordering_by_a_decimal_casts_it_to_real()
    {
        var sql = Sql(c => c.Items.OrderBy(i => i.Price).ThenByDescending(i => i.Discount));

        AssertNoEfFunction(sql);
        Assert.Contains("ORDER BY CAST(\"i\".\"Price\" AS REAL), CAST(\"i\".\"Discount\" AS REAL) DESC", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Ordering_by_decimal_arithmetic_is_not_cast_twice()
    {
        var sql = Sql(c => c.Items.OrderBy(i => i.Price * i.Quantity));

        AssertNoEfFunction(sql);
        Assert.Contains("ORDER BY CAST(\"i\".\"Price\" AS REAL) * CAST(\"i\".\"Quantity\" AS REAL)", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Ordering_by_a_decimal_is_rewritten_in_every_position()
    {
        AssertNoEfFunction(Sql(c => c.Items.OrderBy(i => i.Price).Take(3).OrderBy(i => i.Id)));
        AssertNoEfFunction(Sql(c => c.Items.Select(i => i.Lines.OrderByDescending(l => l.Amount).First().Id)));
        AssertNoEfFunction(Sql(c => c.Items.Select(i => i.Lines.OrderBy(l => l.Amount).Take(2).ToList()))); // ROW_NUMBER
        AssertNoEfFunction(Sql(c => c.Items.OrderBy(i => i.Lines.Max(l => l.Amount))));
        AssertNoEfFunction(Sql(c => c.Items.Select(i => i.Price).Distinct().OrderBy(p => p)));
        AssertNoEfFunction(Sql(c => c.Items.Include(i => i.Lines.OrderBy(l => l.Amount)).AsSplitQuery()));
    }

    [Fact]
    public void The_rewrite_uses_REAL_casts_and_mod()
    {
        var sql = Sql(c => c.Items.Select(i => new { P = i.Price * i.Quantity, R = i.Price % i.Quantity }));

        Assert.Contains("CAST(", sql, StringComparison.Ordinal);
        Assert.Contains(" AS REAL)", sql, StringComparison.Ordinal);
        Assert.Contains("mod(", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void The_cast_is_REAL_and_never_TEXT_even_around_an_integer_operand()
    {
        // The cast must not inherit the TEXT mapping of the decimal expression around it: that would
        // make the division below a text operation and give 0 for 5 / 10000.
        var sql = Sql(c => c.Items.Select(i => (decimal)i.Id / 10000m));

        Assert.Contains("AS REAL)", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("AS TEXT) /", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Deeply_nested_arithmetic_is_translated()
    {
        // 40 nested additions: the old visitor re-walked every subtree at each level.
        var sql = Sql(c => c.Items.Select(i => i.Price
            + i.Quantity + i.Price + i.Quantity + i.Price + i.Quantity + i.Price + i.Quantity + i.Price + i.Quantity
            + i.Price + i.Quantity + i.Price + i.Quantity + i.Price + i.Quantity + i.Price + i.Quantity + i.Price + i.Quantity
            + i.Price + i.Quantity + i.Price + i.Quantity + i.Price + i.Quantity + i.Price + i.Quantity + i.Price + i.Quantity
            + i.Price + i.Quantity + i.Price + i.Quantity + i.Price + i.Quantity + i.Price + i.Quantity + i.Price + i.Quantity));

        AssertNoEfFunction(sql);
    }
}
