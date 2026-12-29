using System.Text.RegularExpressions;
using EfTurso.TestInfrastructure;
using Microsoft.EntityFrameworkCore;

namespace EfTurso.FunctionalTests;

/// <summary>
/// <c>Regex.IsMatch</c> in a query (#247). The Sqlite provider writes it with the <c>REGEXP</c> operator, and the function
/// behind it is up to the server: Turso Cloud has one (PCRE2), sqld has none, and EfTurso.Data adds
/// the one of .NET to a SQLite file. Turso Database has its own.
/// </summary>
[Collection("Cloud")]
[Trait("Category", "CloudSmoke")]
public class TursoRegexTests
{
    private sealed class Word
    {
        public int Id { get; set; }
        public string Text { get; set; } = "";
    }

    private sealed class WordContext : DbContext
    {
        public DbSet<Word> Words => Set<Word>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseTurso(TursoTestTarget.ConnectionString);

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Word>().ToTable("regex_words").Property(w => w.Id).ValueGeneratedNever();
    }

    [TursoFact]
    public async Task It_runs_on_Turso_Cloud_and_on_a_file_and_sqld_refuses_it()
    {
        await using var context = new WordContext();
        await context.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS regex_words");
        await context.Database.ExecuteSqlRawAsync("CREATE TABLE regex_words (Id INTEGER PRIMARY KEY, Text TEXT NOT NULL)");
        try
        {
            await context.Database.ExecuteSqlRawAsync("INSERT INTO regex_words VALUES (1, 'Apple'), (2, 'Banana')");

            var query = context.Words.Where(w => Regex.IsMatch(w.Text, "^A")).Select(w => w.Id);
            if (TursoTestTarget.IsCloud || TursoTestTarget.IsLocalFile)
            {
                Assert.Equal([1], await query.ToListAsync());
                Assert.Equal([true, false], await context.Words.OrderBy(w => w.Id).Select(w => Regex.IsMatch(w.Text, "^A")).ToListAsync());
            }
            else
            {
                var error = await Assert.ThrowsAnyAsync<TursoException>(() => query.ToListAsync());
                Assert.Contains("no such function: REGEXP", error.Message, StringComparison.Ordinal);
            }

            // What the compatibility page suggests for sqld.
            Assert.Equal([1], await context.Words.Where(w => EF.Functions.Like(w.Text, "A%")).Select(w => w.Id).ToListAsync());
            Assert.Equal([1], await context.Words.Where(w => EF.Functions.Glob(w.Text, "A*")).Select(w => w.Id).ToListAsync());
        }
        finally
        {
            await context.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS regex_words");
        }
    }
}
