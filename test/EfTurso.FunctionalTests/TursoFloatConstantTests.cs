using EfTurso.TestInfrastructure;
using Microsoft.EntityFrameworkCore;

namespace EfTurso.FunctionalTests;

/// <summary>
/// A <c>float</c> constant in a query is written by EF Core with the digits of a float (<c>0.1</c>), while SQLite stores
/// the property as a double (<c>0.10000000149011612</c>), so the comparison gives wrong rows (#221). The limit is in the
/// Sqlite provider of EF Core and is documented in <c>docs/COMPATIBILITY.md</c>.
/// </summary>
[Collection("Cloud")]
public class TursoFloatConstantTests
{
    private sealed class Sample
    {
        public int Id { get; set; }
        public float Value { get; set; }
        public double Precise { get; set; }
    }

    private sealed class SampleContext : DbContext
    {
        public DbSet<Sample> Samples => Set<Sample>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseTurso(TursoTestTarget.ConnectionString);

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            var sample = modelBuilder.Entity<Sample>().ToTable("float_constant_samples");
            sample.Property(s => s.Id).ValueGeneratedNever();
        }
    }

    [TursoFact]
    public void A_float_is_compared_correctly_with_a_variable_and_not_with_a_constant()
    {
        using var context = new SampleContext();
        context.Database.ExecuteSqlRaw("DROP TABLE IF EXISTS float_constant_samples");
        context.Database.ExecuteSqlRaw(
            "CREATE TABLE float_constant_samples (Id INTEGER PRIMARY KEY, Value REAL NOT NULL, Precise REAL NOT NULL)");
        try
        {
            context.Samples.AddRange(
                new Sample { Id = 1, Value = 0.1f, Precise = 0.1 },
                new Sample { Id = 2, Value = 0.5f, Precise = 0.5 });
            context.SaveChanges();

            // What to write instead: both send a parameter.
            var value = 0.1f;
            Assert.Equal([1], Ids(context.Samples.Where(s => s.Value == value)));
            Assert.Equal([1], Ids(context.Samples.Where(s => s.Value == EF.Parameter(0.1f))));
            var list = new[] { 0.1f, 0.3f };
            Assert.Equal([1], Ids(context.Samples.Where(s => list.Contains(s.Value))));

            // Not affected: a constant that is exact in binary, and double properties.
            Assert.Equal([2], Ids(context.Samples.Where(s => s.Value == 0.5f)));
            Assert.Equal([1], Ids(context.Samples.Where(s => s.Precise == 0.1)));

            // The wrong results of the limit. If these fail, EF Core has fixed it: update docs/COMPATIBILITY.md.
            Assert.Empty(Ids(context.Samples.Where(s => s.Value == 0.1f)));
            Assert.Equal([1, 2], Ids(context.Samples.Where(s => s.Value != 0.1f)));
            Assert.Empty(Ids(context.Samples.Where(s => s.Value <= 0.1f)));
            Assert.Empty(Ids(context.Samples.Where(s => new[] { 0.1f, 0.3f }.Contains(s.Value))));
        }
        finally
        {
            context.Database.ExecuteSqlRaw("DROP TABLE IF EXISTS float_constant_samples");
        }
    }

    private static List<int> Ids(IQueryable<Sample> query) => query.OrderBy(s => s.Id).Select(s => s.Id).ToList();
}
