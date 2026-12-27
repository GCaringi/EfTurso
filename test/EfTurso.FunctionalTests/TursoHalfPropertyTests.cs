using EfTurso.TestInfrastructure;
using Microsoft.EntityFrameworkCore;

namespace EfTurso.FunctionalTests;

/// <summary>Entity properties of type <see cref="Half"/>, which EF Core maps on SQLite since version 11 (#167).</summary>
[Collection("Cloud")]
public class TursoHalfPropertyTests
{
    private sealed class Reading
    {
        public int Id { get; set; }
        public Half Value { get; set; }
        public Half? Optional { get; set; }
    }

    private sealed class ReadingContext : DbContext
    {
        public DbSet<Reading> Readings => Set<Reading>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseTurso(TursoTestTarget.ConnectionString);

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            var reading = modelBuilder.Entity<Reading>().ToTable("half_property_readings");
            reading.Property(r => r.Id).ValueGeneratedNever();
        }
    }

    [TursoFact]
    public void Half_properties_are_saved_read_updated_and_queried()
    {
        using var context = new ReadingContext();
        context.Database.ExecuteSqlRaw("DROP TABLE IF EXISTS half_property_readings");
        context.Database.ExecuteSqlRaw(
            "CREATE TABLE half_property_readings (Id INTEGER PRIMARY KEY, Value REAL NOT NULL, Optional REAL)");
        try
        {
            var small = (Half)0.1; // not exact in binary: the nearest Half has to come back, not the nearest double
            context.Readings.AddRange(
                new Reading { Id = 1, Value = small, Optional = Half.Epsilon },
                new Reading { Id = 2, Value = Half.MinValue },
                new Reading { Id = 3, Value = Half.MaxValue, Optional = Half.One });
            context.SaveChanges();
            context.ChangeTracker.Clear();

            var readings = context.Readings.OrderBy(r => r.Value).ToList();
            Assert.Equal([2, 1, 3], readings.Select(r => r.Id));
            Assert.Equal([Half.MinValue, small, Half.MaxValue], readings.Select(r => r.Value));
            Assert.Equal([null, Half.Epsilon, Half.One], readings.Select(r => r.Optional));

            Assert.Equal(1, context.Readings.Single(r => r.Value == small).Id);
            Assert.False(context.Readings.Any(r => r.Value == (Half)0.1)); // the limit of constants, documented in docs/COMPATIBILITY.md (#221)
            Assert.Equal(3, context.Readings.Single(r => r.Value > small).Id);
            Assert.Equal(Half.MaxValue, context.Readings.Max(r => r.Value));

            readings[0].Value = Half.Zero;
            readings[0].Optional = small;
            context.SaveChanges();
            context.ChangeTracker.Clear();

            var updated = context.Readings.Single(r => r.Id == 2);
            Assert.Equal(Half.Zero, updated.Value);
            Assert.Equal(small, updated.Optional);
        }
        finally
        {
            context.Database.ExecuteSqlRaw("DROP TABLE IF EXISTS half_property_readings");
        }
    }
}
