using EfTurso.Client;
using EfTurso.TestInfrastructure;
using Microsoft.EntityFrameworkCore;

namespace EfTurso.FunctionalTests;

/// <summary>
/// Ordering by a decimal on a real server (#243). Decimals are stored as TEXT, so the values are chosen to come in
/// another order when they are compared as text: 10.25 before 9.5, and -3 before -20.
/// Tagged CloudSmoke because the fix relies on what the server can do, and sqld is not Turso Cloud.
/// </summary>
[Collection("Cloud")]
[Trait("Category", "CloudSmoke")]
public class TursoDecimalOrderingTests
{
    private const string Table = "decimal_ordering_items";

    private sealed class Item
    {
        public int Id { get; set; }
        public int GroupId { get; set; }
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
    public async Task Decimals_are_ordered_by_value_and_not_as_text()
    {
        await using var context = new ItemContext();
        await context.Database.ExecuteSqlRawAsync($"DROP TABLE IF EXISTS {Table}");
        await context.Database.ExecuteSqlRawAsync(
            $"CREATE TABLE {Table} (Id INTEGER PRIMARY KEY, GroupId INTEGER NOT NULL, Price TEXT NOT NULL, Discount TEXT)");
        try
        {
            context.Items.AddRange(
                new Item { Id = 1, GroupId = 1, Price = 9.5m, Discount = 10m },
                new Item { Id = 2, GroupId = 1, Price = 10.25m, Discount = null },
                new Item { Id = 3, GroupId = 1, Price = 100m, Discount = 2.5m },
                new Item { Id = 4, GroupId = 2, Price = -3m, Discount = -1m },
                new Item { Id = 5, GroupId = 2, Price = -20m, Discount = null });
            await context.SaveChangesAsync();

            // Why the provider has to rewrite the collation of the Sqlite provider: the server does not have it.
            var error = await Assert.ThrowsAnyAsync<TursoException>(
                () => context.Database.ExecuteSqlRawAsync($"SELECT Id FROM {Table} ORDER BY Price COLLATE EF_DECIMAL"));
            Assert.Contains("EF_DECIMAL", error.Message, StringComparison.Ordinal);

            Assert.Equal([5, 4, 1, 2, 3], await context.Items.OrderBy(i => i.Price).Select(i => i.Id).ToListAsync());
            Assert.Equal([3, 2, 1, 4, 5], await context.Items.OrderByDescending(i => i.Price).Select(i => i.Id).ToListAsync());
            Assert.Equal(
                [2, 5, 4, 3, 1], // NULL comes first, as for any other type in SQLite
                await context.Items.OrderBy(i => i.Discount).ThenByDescending(i => i.Price).Select(i => i.Id).ToListAsync());
            Assert.Equal([3, 2, 1, 4, 5], await context.Items.OrderBy(i => i.Price * -2m).Select(i => i.Id).ToListAsync());
            Assert.Equal(100m, (await context.Items.OrderByDescending(i => i.Price).FirstAsync()).Price);
            Assert.Equal([-20m, -3m, 9.5m, 10.25m, 100m], await context.Items.Select(i => i.Price).Distinct().OrderBy(p => p).ToListAsync());

            // The first two of each group, with ROW_NUMBER.
            var groups = await context.Items
                .Select(i => i.GroupId).Distinct().OrderBy(g => g)
                .Select(g => context.Items.Where(i => i.GroupId == g).OrderBy(i => i.Price).Select(i => i.Id).Take(2).ToList())
                .ToListAsync();
            Assert.Equal([[1, 2], [5, 4]], groups);
        }
        finally
        {
            await context.Database.ExecuteSqlRawAsync($"DROP TABLE IF EXISTS {Table}");
        }
    }
}
