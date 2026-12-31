using System.Globalization;
using EfTurso.TestInfrastructure;
using Microsoft.EntityFrameworkCore;

namespace EfTurso.FunctionalTests;

/// <summary>
/// Equality between decimals (#322). They are stored as TEXT and compared as text, so the same number has to be stored in one
/// form, whatever its zeros at the end are: the one of the constants that EF Core writes.
/// </summary>
[Collection("Cloud")]
public class TursoDecimalEqualityTests
{
    private const string Table = "decimal_equality_items";

    private sealed class Item
    {
        public int Id { get; set; }
        public decimal Price { get; set; }
        public decimal? Discount { get; set; }
    }

    private sealed class ItemContext : DbContext
    {
        public DbSet<Item> Items => Set<Item>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseTurso(TursoTestTarget.ConnectionString);

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Item>().ToTable(Table).Property(i => i.Id).ValueGeneratedNever();
    }

    [TursoFact]
    public async Task Decimals_are_equal_whatever_their_zeros_are()
        => await RunAsync(async context =>
        {
            context.Items.AddRange(
                new Item { Id = 1, Price = 10m, Discount = 0m },
                new Item { Id = 2, Price = 10.00m, Discount = 0.00m },
                new Item { Id = 3, Price = 1.50m, Discount = null },
                new Item { Id = 4, Price = 79228162514264337593543950335m, Discount = -0.500m },
                new Item { Id = 5, Price = 0.1000000000000000000000000001m, Discount = 1.5m });
            await context.SaveChangesAsync();

            await CheckAsync(context);
            Assert.Equal(79228162514264337593543950335m, (await context.Items.AsNoTracking().SingleAsync(i => i.Id == 4)).Price);
            Assert.Equal([5], await IdsAsync(context.Items.Where(i => i.Price == 0.1000000000000000000000000001m)));
        });

    // The SQL of the CHANGELOG, for a database written by an earlier version.
    [TursoFact]
    public async Task The_values_of_an_earlier_version_can_be_converted()
        => await RunAsync(async context =>
        {
            await context.Database.ExecuteSqlRawAsync(
                $"INSERT INTO {Table} VALUES (1, '10', '0'), (2, '10.00', '0.00'), (3, '1.50', NULL), (4, '79228162514264337593543950335', '-0.500'), (5, '100.0', '1.5')");
            foreach (var column in new[] { "Price", "Discount" })
            {
#pragma warning disable EF1002 // The names are constants of this test.
                await context.Database.ExecuteSqlRawAsync(
                    $"""
                    UPDATE "{Table}" SET "{column}" = CASE
                        WHEN "{column}" NOT LIKE '%.%' THEN "{column}" || '.0'
                        WHEN rtrim("{column}", '0') LIKE '%.' THEN rtrim("{column}", '0') || '0'
                        ELSE rtrim("{column}", '0') END
                    WHERE typeof("{column}") = 'text'
                    """);
#pragma warning restore EF1002
            }

            await CheckAsync(context);
            Assert.Equal([5], await IdsAsync(context.Items.Where(i => i.Price == 100m)));
            Assert.Equal([4], await IdsAsync(context.Items.Where(i => i.Price == decimal.MaxValue)));
        });

    private static async Task CheckAsync(ItemContext context)
    {
        Assert.Equal([1, 2], await IdsAsync(context.Items.Where(i => i.Price == 10m)));
        foreach (var ten in new[] { 10m, 10.0m, 10.000m })
        {
            Assert.Equal([1, 2], await IdsAsync(context.Items.Where(i => i.Price == ten)));
            Assert.Equal([3, 4, 5], await IdsAsync(context.Items.Where(i => i.Price != ten)));
        }

        var prices = new[] { 10.00m, 1.5m };
        Assert.Equal([1, 2, 3], await IdsAsync(context.Items.Where(i => prices.Contains(i.Price))));
        Assert.Equal([1, 2], await IdsAsync(context.Items.Where(i => i.Discount == 0m)));
        Assert.Equal([4], await IdsAsync(context.Items.Where(i => i.Discount == -0.5m)));
        Assert.Equal([3], await IdsAsync(context.Items.Where(i => i.Price == context.Items.Single(o => o.Id == 5).Discount)));
        Assert.Equal(4, await context.Items.Select(i => i.Price).Distinct().CountAsync());
        Assert.Equal(2, await context.Items.GroupBy(i => i.Price).Where(g => g.Count() == 2).Select(g => g.Count()).SingleAsync());
        Assert.Equal("1.5", (await context.Items.AsNoTracking().SingleAsync(i => i.Id == 3)).Price.ToString(CultureInfo.InvariantCulture));
    }

    private static Task<List<int>> IdsAsync(IQueryable<Item> items) => items.OrderBy(i => i.Id).Select(i => i.Id).ToListAsync();

    private static async Task RunAsync(Func<ItemContext, Task> test)
    {
        await using var context = new ItemContext();
        await context.Database.ExecuteSqlRawAsync($"DROP TABLE IF EXISTS {Table}");
        await context.Database.ExecuteSqlRawAsync($"CREATE TABLE {Table} (Id INTEGER PRIMARY KEY, Price TEXT NOT NULL, Discount TEXT)");
        try
        {
            await test(context);
        }
        finally
        {
            await context.Database.ExecuteSqlRawAsync($"DROP TABLE IF EXISTS {Table}");
        }
    }
}
