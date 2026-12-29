#pragma warning disable EF1001 // the design-time services of the provider are internal API
using EfTurso.FunctionalTests.TestUtilities;
using EfTurso.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Scaffolding;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace EfTurso.FunctionalTests;

/// <summary>
/// The new engine of Turso keeps tables of its own in the database (<c>__turso_internal_%</c>). They are not tables of the
/// application: a database that only has those is empty. On sqld the test creates one.
/// </summary>
[Collection("Cloud")]
public class TursoInternalTablesTests
{
    private const string Internal = "__turso_internal_eftest";

    private sealed class Note
    {
        public int Id { get; set; }
    }

    private sealed class NoteContext : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseTurso(TursoTestTarget.ConnectionString);

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Note>().ToTable("internal_notes");
    }

    [TursoFact]
    public async Task EnsureCreated_and_scaffolding_do_not_take_them_for_tables_of_the_application()
    {
        await TursoTestStore.DropAllTablesAsync(TursoTestTarget.ConnectionString);
        await using var context = new NoteContext();
        var created = await TryCreateInternalTableAsync(context);
        try
        {
            Assert.False(await context.GetService<IRelationalDatabaseCreator>().HasTablesAsync());
            Assert.True(await context.Database.EnsureCreatedAsync());
            Assert.True(await context.GetService<IRelationalDatabaseCreator>().HasTablesAsync());

            var services = new ServiceCollection().AddEntityFrameworkDesignTimeServices();
            new TursoDesignTimeServices().ConfigureDesignTimeServices(services);
            await using var provider = services.BuildServiceProvider();
            var model = provider.CreateScope().ServiceProvider.GetRequiredService<IDatabaseModelFactory>()
                .Create(TursoTestTarget.ConnectionString, new DatabaseModelFactoryOptions());
            Assert.Equal(["internal_notes"], model.Tables.Select(t => t.Name));
        }
        finally
        {
            if (created)
            {
                await context.Database.ExecuteSqlRawAsync($"DROP TABLE {Internal}");
            }

            await TursoTestStore.DropAllTablesAsync(TursoTestTarget.ConnectionString);
        }
    }

    // The new engine reserves the prefix and refuses the statement: there its own table does the job.
    private static async Task<bool> TryCreateInternalTableAsync(DbContext context)
    {
        try
        {
            await context.Database.ExecuteSqlRawAsync($"CREATE TABLE {Internal} (x)");
            return true;
        }
        catch (TursoException)
        {
            return false;
        }
    }
}
