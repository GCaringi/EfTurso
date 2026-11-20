using EfTurso.TestInfrastructure;
using Microsoft.EntityFrameworkCore;

namespace EfTurso.FunctionalTests;

/// <summary>
/// Decimal <c>%</c> must keep its fractional part. SQLite's own <c>%</c> operator truncates both
/// operands to integers (<c>5.5 % 2</c> is 1), so the provider translates the <c>ef_mod</c> helper to
/// the built-in <c>mod()</c> function instead (#12). Tagged CloudSmoke so the release gate also proves
/// that Turso Cloud has <c>mod()</c>.
/// </summary>
[Collection("Cloud")]
[Trait("Category", "CloudSmoke")]
public class TursoDecimalModuloTests
{
    private sealed class Measure
    {
        public int Id { get; set; }
        public decimal Value { get; set; }
        public decimal Divisor { get; set; }
    }

    private sealed class MeasureContext : DbContext
    {
        public DbSet<Measure> Measures => Set<Measure>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseTurso(TursoTestTarget.ConnectionString);

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Measure>().ToTable("decimal_modulo_measures");
    }

    [Fact]
    public void ToQueryString_uses_mod_and_never_the_integer_operator()
    {
        using var context = new MeasureContext();

        var sql = context.Measures.Select(m => m.Value % m.Divisor).ToQueryString();

        Assert.Contains("mod(CAST(", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("ef_", sql, StringComparison.Ordinal);
        Assert.DoesNotContain(" % ", sql, StringComparison.Ordinal);
    }

    [TursoFact]
    public void Fractional_operands_keep_their_remainder()
    {
        using var context = new MeasureContext();
        context.Database.ExecuteSqlRaw("DROP TABLE IF EXISTS decimal_modulo_measures");
        context.Database.ExecuteSqlRaw(
            "CREATE TABLE decimal_modulo_measures (Id INTEGER PRIMARY KEY, Value TEXT NOT NULL, Divisor TEXT NOT NULL)");
        try
        {
            context.Measures.AddRange(
                new Measure { Id = 1, Value = 5.5m, Divisor = 2m },
                new Measure { Id = 2, Value = -5.5m, Divisor = 2m },
                new Measure { Id = 3, Value = 5.5m, Divisor = -2m },
                new Measure { Id = 4, Value = 7m, Divisor = 2.5m },
                new Measure { Id = 5, Value = 10m, Divisor = 5m });
            context.SaveChanges();

            var remainders = context.Measures
                .OrderBy(m => m.Id)
                .Select(m => m.Value % m.Divisor)
                .ToList();

            Assert.Equal([1.5m, -1.5m, 1.5m, 2m, 0m], remainders);

            // The remainder is also usable in an ordered comparison against a constant.
            Assert.Equal([1, 3], context.Measures.Where(m => m.Value % 2 > 1m).OrderBy(m => m.Id).Select(m => m.Id).ToList());

            // Equality too (#93): the REAL result must not be compared with a TEXT constant.
            Assert.Equal([1, 3], context.Measures.Where(m => m.Value % 2 == 1.5m).OrderBy(m => m.Id).Select(m => m.Id).ToList());
            Assert.Equal([2, 4, 5], context.Measures.Where(m => m.Value % 2 != 1.5m).OrderBy(m => m.Id).Select(m => m.Id).ToList());
            Assert.Equal([5], context.Measures.Where(m => m.Value / m.Divisor == 2m).Select(m => m.Id).ToList());
            var expected = 1.5m;
            Assert.Equal([1, 3], context.Measures.Where(m => m.Value % 2 == expected).OrderBy(m => m.Id).Select(m => m.Id).ToList());
        }
        finally
        {
            context.Database.ExecuteSqlRaw("DROP TABLE IF EXISTS decimal_modulo_measures");
        }
    }
}
