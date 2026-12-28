using System.Text.RegularExpressions;
using EfTurso.Data;
using EfTurso.TestInfrastructure;
using Microsoft.EntityFrameworkCore;

namespace EfTurso.FunctionalTests;

/// <summary>
/// <c>Regex.IsMatch</c> in a query (#247). SQLite has the <c>REGEXP</c> operator but not the function behind it, and
/// neither does the server. Tagged CloudSmoke because it relies on what the server has, and sqld is not Turso Cloud.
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
    public async Task A_filter_is_refused_before_the_server_and_a_projection_runs_on_the_client()
    {
        await using var context = new WordContext();
        await context.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS regex_words");
        await context.Database.ExecuteSqlRawAsync("CREATE TABLE regex_words (Id INTEGER PRIMARY KEY, Text TEXT NOT NULL)");
        try
        {
            await context.Database.ExecuteSqlRawAsync("INSERT INTO regex_words VALUES (1, 'Apple'), (2, 'Banana')");

            // Why the provider does not translate it. If this ever works, the translation can come back.
            var server = await Assert.ThrowsAsync<HranaException>(
                () => context.Database.ExecuteSqlRawAsync("SELECT Id FROM regex_words WHERE Text REGEXP '^A'"));
            Assert.Contains("REGEXP", server.Message, StringComparison.OrdinalIgnoreCase);

            var error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => context.Words.Where(w => Regex.IsMatch(w.Text, "^A")).ToListAsync());
            Assert.Contains("Regex.IsMatch", error.Message, StringComparison.Ordinal);
            Assert.Contains("AsEnumerable", error.Message, StringComparison.Ordinal);

            Assert.Equal([true, false], await context.Words.OrderBy(w => w.Id).Select(w => Regex.IsMatch(w.Text, "^A")).ToListAsync());

            // What the compatibility page suggests instead.
            Assert.Equal([1], await context.Words.Where(w => EF.Functions.Like(w.Text, "A%")).Select(w => w.Id).ToListAsync());
            Assert.Equal([1], await context.Words.Where(w => EF.Functions.Glob(w.Text, "A*")).Select(w => w.Id).ToListAsync());
        }
        finally
        {
            await context.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS regex_words");
        }
    }
}
