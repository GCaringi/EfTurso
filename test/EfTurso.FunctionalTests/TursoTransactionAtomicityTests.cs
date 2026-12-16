#pragma warning disable EF1002
using EfTurso.TestInfrastructure;
using Microsoft.EntityFrameworkCore;

namespace EfTurso.FunctionalTests;

/// <summary>
/// Several <c>SaveChanges</c> calls in one user transaction (#148): each one reads generated keys back with
/// <c>RETURNING</c>, in its own requests, and a final rollback must undo them all.
/// </summary>
[Collection("Cloud")]
[Trait("Category", "CloudSmoke")]
public class TursoTransactionAtomicityTests
{
    private sealed class Item
    {
        public int Id { get; set; }

        public string Name { get; set; } = "";
    }

    private sealed class AtomicityContext(string table) : DbContext
    {
        public DbSet<Item> Items => Set<Item>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseTurso(TursoTestTarget.ConnectionString);

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Item>().ToTable(table);
    }

    [TursoFact]
    public async Task Rollback_undoes_every_SaveChanges_of_a_user_transaction()
    {
        const string Table = "AtomicityItems";
        await using var context = new AtomicityContext(Table);
        await using var observer = new AtomicityContext(Table);
        await context.Database.ExecuteSqlRawAsync($"DROP TABLE IF EXISTS \"{Table}\"");
        await context.Database.ExecuteSqlRawAsync(
            $"CREATE TABLE \"{Table}\" (\"Id\" INTEGER PRIMARY KEY AUTOINCREMENT, \"Name\" TEXT NOT NULL)");
        try
        {
            await using (var transaction = await context.Database.BeginTransactionAsync())
            {
                var first = new Item { Name = "first" };
                context.Add(first);
                await context.SaveChangesAsync();

                var second = new Item { Name = "second" };
                var third = new Item { Name = "third" };
                context.AddRange(second, third);
                await context.SaveChangesAsync();

                first.Name = "changed";
                await context.SaveChangesAsync();

                Assert.All([first, second, third], item => Assert.NotEqual(0, item.Id));
                Assert.Equal(3, await context.Items.CountAsync());
                Assert.Equal(0, await observer.Items.CountAsync());

                await transaction.RollbackAsync();
            }

            Assert.Equal(0, await observer.Items.CountAsync());
        }
        finally
        {
            await context.Database.ExecuteSqlRawAsync($"DROP TABLE IF EXISTS \"{Table}\"");
        }
    }
}
