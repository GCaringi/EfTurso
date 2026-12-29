using EfTurso.TestInfrastructure;
using Microsoft.EntityFrameworkCore;

namespace EfTurso.FunctionalTests;

/// <summary>
/// The LINQ translations that are new in EF Core 11, on a real server (#165). The decimals are chosen to give another
/// result when they are compared as text. Tagged CloudSmoke: the SQL parser of the server decides what works, and sqld is
/// not Turso Cloud.
/// </summary>
[Collection("Cloud")]
[Trait("Category", "CloudSmoke")]
public class TursoEfCore11QueryTests
{
    private sealed class Category
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public List<Product> Products { get; set; } = [];
    }

    private sealed class Product
    {
        public int Id { get; set; }
        public int? CategoryId { get; set; }
        public string Name { get; set; } = "";
        public decimal Price { get; set; }
        public int Stock { get; set; }
        public TimeOnly OpensAt { get; set; }
        public byte[] Photo { get; set; } = [];
    }

    private sealed class ShopContext : DbContext
    {
        public DbSet<Category> Categories => Set<Category>();
        public DbSet<Product> Products => Set<Product>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseTurso(TursoTestTarget.ConnectionString);

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Category>().ToTable("ef11_categories").Property(c => c.Id).ValueGeneratedNever();
            modelBuilder.Entity<Product>().ToTable("ef11_products").Property(p => p.Id).ValueGeneratedNever();
        }
    }

    private static async Task DropAsync(ShopContext context)
        => await context.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS ef11_products; DROP TABLE IF EXISTS ef11_categories;");

    private static async Task RunAsync(Func<ShopContext, Task> test)
    {
        await using var context = new ShopContext();
        await DropAsync(context);
        try
        {
            await context.Database.ExecuteSqlRawAsync(context.Database.GenerateCreateScript());
            context.Categories.AddRange(
                new Category { Id = 1, Name = "fruit" },
                new Category { Id = 2, Name = "bread" },
                new Category { Id = 3, Name = "empty" });
            context.Products.AddRange(
                new Product { Id = 1, CategoryId = 1, Name = "pear", Price = 9.5m, Stock = 0, OpensAt = new TimeOnly(8, 30, 15), Photo = [1] },
                new Product { Id = 2, CategoryId = 1, Name = "apple", Price = 10.25m, Stock = 5 },
                new Product { Id = 3, CategoryId = 1, Name = "melon", Price = 100m, Stock = 2 },
                new Product { Id = 4, CategoryId = 2, Name = "roll", Price = 2.75m, Stock = 7 },
                new Product { Id = 5, CategoryId = 2, Name = "loaf", Price = 12m, Stock = 1 },
                new Product { Id = 6, CategoryId = null, Name = "gift", Price = 1m, Stock = 3 });
            await context.SaveChangesAsync();
            context.ChangeTracker.Clear();
            await test(context);
        }
        finally
        {
            await DropAsync(context);
        }
    }

    [TursoFact]
    public Task MaxBy_and_MinBy_compare_decimals_by_value()
        => RunAsync(async context =>
        {
            Assert.Equal("melon", (await context.Products.MaxByAsync(p => p.Price))!.Name);
            Assert.Equal("gift", context.Products.MinBy(p => p.Price)!.Name);

            Assert.Equal(
                [("fruit", "melon", "pear"), ("bread", "loaf", "roll")],
                (await context.Categories.Where(c => c.Products.Any()).OrderBy(c => c.Id)
                    .Select(c => new { c.Name, Max = c.Products.MaxBy(p => p.Price)!.Name, Min = c.Products.MinBy(p => p.Price)!.Name })
                    .ToListAsync()).Select(x => (x.Name, x.Max, x.Min)));

            Assert.Equal(
                ["melon", "loaf"],
                await context.Products.Where(p => p.CategoryId != null).GroupBy(p => p.CategoryId).OrderBy(g => g.Key)
                    .Select(g => g.MaxBy(p => p.Price)!.Name).ToListAsync());
        });

    [TursoFact]
    public Task Decimal_aggregates_over_a_navigation_come_back_by_value()
        => RunAsync(async context =>
        {
            var totals = await context.Categories.OrderByDescending(c => c.Products.Max(p => (decimal?)p.Price))
                .Select(c => new { c.Name, Max = c.Products.Max(p => (decimal?)p.Price), Sum = c.Products.Sum(p => p.Price) })
                .ToListAsync();

            Assert.Equal(
                [("fruit", 100m, 119.75m), ("bread", 12m, 14.75m), ("empty", null, 0m)],
                totals.Select(t => (t.Name, t.Max, t.Sum)));
        });

    [TursoFact]
    public Task The_first_of_each_group_can_be_filtered()
        => RunAsync(async context =>
        {
            var dearest = await context.Products.Where(p => p.CategoryId != null).GroupBy(p => p.CategoryId)
                .Select(g => g.OrderByDescending(p => p.Price).First())
                .Where(p => p.Stock > 1)
                .ToListAsync();

            Assert.Equal("melon", Assert.Single(dearest).Name);
        });

    [TursoFact]
    public Task FullJoin_keeps_the_rows_without_a_match_on_both_sides()
        => RunAsync(async context =>
        {
            var query = context.Categories
                .FullJoin(context.Products, c => (int?)c.Id, p => p.CategoryId, (c, p) => new { Category = c!.Name, Product = p!.Name });
            if (TursoTestTarget.IsTursoDatabase && TursoTestTarget.IsLocalFile)
            {
                // The index of the foreign key is on the column of the join: see TursoNorthwindJoinQueryTest.
                await Assert.ThrowsAnyAsync<TursoException>(() => query.ToListAsync());
                return;
            }

            var rows = await query.ToListAsync();

            Assert.Equal(
                [(null, "gift"), ("bread", "loaf"), ("bread", "roll"), ("empty", null), ("fruit", "apple"), ("fruit", "melon"), ("fruit", "pear")],
                rows.Select(r => ((string?)r.Category, (string?)r.Product)).Order());
        });

    [TursoFact]
    public Task An_ordered_string_Join_of_a_group_is_done_on_the_client()
        => RunAsync(async context =>
        {
            var groups = context.Products.Where(p => p.CategoryId != null).GroupBy(p => p.CategoryId).OrderBy(g => g.Key);

            Assert.Equal(
                ["apple, melon, pear", "loaf, roll"],
                await groups.Select(g => string.Join(", ", g.OrderBy(p => p.Name).Select(p => p.Name))).ToListAsync());
            Assert.Equal(
                ["pear, apple, melon", "roll, loaf"],
                await groups.Select(g => string.Join(", ", g.OrderBy(p => p.Price).Select(p => p.Name))).ToListAsync());
            Assert.Equal(
                ["pearmelonapple", "loafroll"],
                await groups.Select(g => string.Concat(g.OrderBy(p => p.Stock).Select(p => p.Name))).ToListAsync());

            // In a filter there is no client to do it: a clear error, before anything is sent.
            var error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => groups.Where(g => string.Join(", ", g.OrderBy(p => p.Name).Select(p => p.Name)) == "loaf, roll").Select(g => g.Key).ToListAsync());
            Assert.Contains("could not be translated", error.Message, StringComparison.Ordinal);
        });

    [TursoFact]
    public Task The_smaller_translations_work()
        => RunAsync(async context =>
        {
            var time = await context.Products.Where(p => p.Id == 1).Select(p => new { p.OpensAt.Hour, p.OpensAt.Minute, p.OpensAt.Second }).SingleAsync();
            Assert.Equal((8, 30, 15), (time.Hour, time.Minute, time.Second));

            Assert.Equal(1, (await context.Products.SingleAsync(p => p.Photo.Any())).Id);

            var ids = new List<int> { 2, 4 };
            Assert.Equal([2, 4], await context.Products.Where(p => ids.Exists(id => id == p.Id)).OrderBy(p => p.Id).Select(p => p.Id).ToListAsync());

            Assert.Equal(
                [null, 5, 2],
                await context.Products.Where(p => p.CategoryId == 1).OrderBy(p => p.Id).Select(p => p.Stock == 0 ? (int?)null : p.Stock).ToListAsync());
        });
}
