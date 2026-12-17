using EfTurso.TestInfrastructure;
using Microsoft.EntityFrameworkCore;

namespace EfTurso.FunctionalTests;

/// <summary>
/// Decimal aggregates and arithmetic are computed by the server as REAL: the decimal that comes back must not show the
/// digits of the binary value (<c>1.229999...</c> for <c>1.23</c>), which is what .NET 11 does by itself (#163). The
/// values are chosen so that a double cannot hold them exactly.
/// </summary>
[Collection("Cloud")]
public class TursoDecimalAggregateTests
{
    private sealed class Price
    {
        public int Id { get; set; }
        public decimal Amount { get; set; }
    }

    private sealed class PriceContext : DbContext
    {
        public DbSet<Price> Prices => Set<Price>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseTurso(TursoTestTarget.ConnectionString);

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Price>().ToTable("decimal_aggregate_prices");
    }

    [TursoFact]
    public void Computed_decimals_come_back_without_binary_digits()
    {
        using var context = new PriceContext();
        context.Database.ExecuteSqlRaw("DROP TABLE IF EXISTS decimal_aggregate_prices");
        context.Database.ExecuteSqlRaw(
            "CREATE TABLE decimal_aggregate_prices (Id INTEGER PRIMARY KEY, Amount TEXT NOT NULL)");
        try
        {
            context.Prices.AddRange(
                new Price { Id = 1, Amount = 1.23m },
                new Price { Id = 2, Amount = 4.56m },
                new Price { Id = 3, Amount = 9.99m });
            context.SaveChanges();

            Assert.Equal(1.23m, context.Prices.Min(p => p.Amount));
            Assert.Equal(9.99m, context.Prices.Max(p => p.Amount));
            Assert.Equal(15.78m, context.Prices.Sum(p => p.Amount));
            Assert.Equal(5.26m, context.Prices.Average(p => p.Amount));
            Assert.Equal(
                [2.46m, 9.12m, 19.98m],
                context.Prices.OrderBy(p => p.Id).Select(p => p.Amount * 2m).ToList());
        }
        finally
        {
            context.Database.ExecuteSqlRaw("DROP TABLE IF EXISTS decimal_aggregate_prices");
        }
    }
}
