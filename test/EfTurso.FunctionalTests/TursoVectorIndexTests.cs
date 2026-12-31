#pragma warning disable EF1001 // the design-time services of the provider are internal API
#if !TURSO_DATABASE
using EfTurso.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Design;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.EntityFrameworkCore.Scaffolding;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace EfTurso.FunctionalTests;

/// <summary>
/// Vector indexes of libSQL (#282). On a SQLite file, which has none, the same code runs without the index.
/// </summary>
[Collection("Cloud")]
[Trait("Category", "CloudSmoke")]
public class TursoVectorIndexTests
{
    private const string IndexName = "ix_vindex_embedding";

    private sealed class Document
    {
        public string Code { get; set; } = ""; // a text key: the index gives back the rowid
        public float[]? Embedding { get; set; }
        public float[] Place { get; set; } = [];
        public string? Title { get; set; }
        public int AuthorId { get; set; }
        public Author? Author { get; set; }
    }

    private sealed class Author
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
    }

    /// <summary>The steps of an application whose model changes.</summary>
    private enum Step
    {
        NoIndex,
        First,
        OtherOptions,
        OtherName,
        Rebuilt,
    }

    private sealed class Documents(Step step = Step.First, bool filtered = false) : DbContext
    {
        public DbSet<Document> Items => Set<Document>();

        public (Step, bool) Key => (step, filtered);

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseTurso(TursoTestTarget.ConnectionString).ReplaceService<IModelCacheKeyFactory, StepKey>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Author>(b =>
            {
                b.ToTable("vindex_authors").Property(a => a.Id).ValueGeneratedNever();
                b.HasData(new Author { Id = 1, Name = "Ada" }, new Author { Id = 2, Name = "Bruno" });
            });
            modelBuilder.Entity<Document>(b =>
            {
                b.ToTable("vindex {documents}").HasKey(d => d.Code);
                b.Property(d => d.Embedding).HasColumnType("F32_BLOB(3)").HasColumnName("the vector");
                b.Property(d => d.Place).HasColumnType("F32_BLOB(2)");
                b.HasIndex(d => d.AuthorId, "ix_vindex_author");
                if (step == Step.Rebuilt)
                {
                    b.Property(d => d.Title).IsRequired();
                }

                if (step != Step.NoIndex)
                {
                    b.HasIndex(d => d.Embedding).HasDatabaseName(step == Step.OtherName ? "ix_vindex_renamed" : IndexName).IsVectorIndex(
                        VectorMetric.Cosine, step == Step.OtherOptions ? 30 : null, step == Step.OtherOptions ? VectorCompression.Float8 : null);
                    b.HasIndex(d => d.Place, "ix_vindex_place").IsVectorIndex(VectorMetric.L2);
                }

                if (filtered)
                {
                    b.HasQueryFilter(d => d.Code != "a");
                }
            });
        }
    }

    private sealed class StepKey : IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime) => (context.GetType(), ((Documents)context).Key, designTime);
    }

    private static bool HasIndexes => !TursoTestTarget.IsSqlite;

    private static async Task RunAsync(Func<Documents, Task> test, Step step = Step.First)
    {
        await using var context = new Documents(step);
        await DropAsync(context);
        try
        {
            await context.Database.ExecuteSqlRawAsync(context.Database.GenerateCreateScript().Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal));
            context.Items.AddRange(
                new Document { Code = "d", Embedding = [-1, 0, 0], Place = [9, 9], Title = "four", AuthorId = 2 },
                new Document { Code = "c", Embedding = [0, 1, 0], Place = [3, 4], Title = "three", AuthorId = 2 },
                new Document { Code = "a", Embedding = [1, 0, 0], Place = [0, 0], Title = "one", AuthorId = 1 },
                new Document { Code = "n", Embedding = null, Place = [100, 100], AuthorId = 1 },
                new Document { Code = "b", Embedding = [0.9f, 0.1f, 0], Place = [1, 1], Title = "two", AuthorId = 2 });
            await context.SaveChangesAsync();
            context.ChangeTracker.Clear();
            await test(context);
        }
        finally
        {
            await DropAsync(context);
        }
    }

    private static async Task DropAsync(DbContext context)
    {
        await context.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS \"vindex {{documents}}\"");
        await context.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS vindex_authors");
    }

    private static async Task<Dictionary<string, string>> IndexesAsync(DbContext context)
        => await context.Database.SqlQueryRaw<string>(
                "SELECT name || '|' || sql AS Value FROM sqlite_master WHERE type = 'index' AND sql LIKE '%libsql_vector_idx%' AND name LIKE 'ix_vindex%'")
            .ToDictionaryAsync(v => v[..v.IndexOf('|', StringComparison.Ordinal)], v => v[(v.IndexOf('|', StringComparison.Ordinal) + 1)..]);

    [TursoFact]
    public async Task The_closest_rows_come_first()
        => await RunAsync(async context =>
        {
            float[] question = [1, 0, 0];
            var search = context.Items.VectorSearch(d => d.Embedding, question, 3);
            Assert.Equal(["a", "b", "c"], (await search.ToListAsync()).Select(d => d.Code));
            Assert.Equal(question, (await search.FirstAsync()).Embedding);
            Assert.Equal(["a", "b", "c"], context.Items.VectorSearch(d => d.Embedding, question, 3).Select(d => d.Code).ToList());

            // All of them, but the one without a vector.
            Assert.Equal(["a", "b", "c", "d"], await context.Items.VectorSearch(d => d.Embedding, question, 100).Select(d => d.Code).ToListAsync());

            // The other metric.
            Assert.Equal(["c", "b"], await context.Items.VectorSearch(d => d.Place, [3, 3], 2).Select(d => d.Code).ToListAsync());

            if (HasIndexes)
            {
                Assert.Contains("vector_top_k('ix_vindex_embedding'", search.ToQueryString(), StringComparison.Ordinal);
            }
        });

    [TursoFact]
    public async Task What_follows_works_on_the_rows_found()
        => await RunAsync(async context =>
        {
            float[] question = [1, 0, 0];
            var search = context.Items.VectorSearch(d => d.Embedding, question, 3);
            Assert.Equal(["b", "c"], await search.Where(d => d.AuthorId == 2).Select(d => d.Code).ToListAsync());
            Assert.Equal(3, await search.CountAsync());
            Assert.Equal(["a"], await search.Take(1).Select(d => d.Code).ToListAsync());
            Assert.Equal(["c", "b", "a"], await search.OrderByDescending(d => d.Code).Select(d => d.Code).ToListAsync());
            Assert.Equal(["Ada", "Bruno", "Bruno"], (await search.Include(d => d.Author).ToListAsync()).Select(d => d.Author!.Name));

            var joined = await search.Join(context.Set<Author>(), d => d.AuthorId, a => a.Id, (d, a) => new { d, a })
                .OrderBy(r => EF.Functions.VectorDistanceCosine(r.d.Embedding, question))
                .Select(r => new { r.d.Code, r.a.Name, Distance = EF.Functions.VectorDistanceCosine(r.d.Embedding, question) }).ToListAsync();
            Assert.Equal(["a Ada", "b Bruno", "c Bruno"], joined.Select(r => $"{r.Code} {r.Name}"));
            Assert.Equal(1, joined[2].Distance, 0.00001);

            // A query filter of the model is a Where like the others, with an index and without.
            await using var filtered = new Documents(filtered: true);
            Assert.Equal(["b"], await filtered.Items.VectorSearch(d => d.Embedding, question, 2).Select(d => d.Code).ToListAsync());
        });

    [TursoFact]
    public async Task The_index_follows_the_changes_of_the_rows()
        => await RunAsync(async context =>
        {
            float[] question = [0, 0, 1];
            var closest = context.Items.VectorSearch(d => d.Embedding, question, 1).Select(d => d.Code);
            await context.Items.Where(d => d.Code == "d").ExecuteUpdateAsync(s => s.SetProperty(d => d.Embedding, new[] { 0f, 0.1f, 1f }));
            Assert.Equal("d", await closest.SingleAsync());

            var row = await context.Items.SingleAsync(d => d.Code == "n");
            row.Embedding = [0, 0, 5];
            await context.SaveChangesAsync();
            Assert.Equal("n", await closest.SingleAsync());

            // The last step: in a table of a few rows, libSQL at times misses a vector that is written after a delete.
            await context.Items.Where(d => d.Code == "n").ExecuteDeleteAsync();
            Assert.DoesNotContain("n", await context.Items.VectorSearch(d => d.Embedding, question, 10).Select(d => d.Code).ToListAsync());
        });

    [TursoFact]
    public async Task Wrong_searches_are_refused_before_they_are_sent()
        => await RunAsync(async context =>
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => context.Items.VectorSearch(d => d.Embedding, [1, 0, 0], 0)); // libSQL would crash
            Assert.Throws<ArgumentOutOfRangeException>(() => context.Items.VectorSearch(d => d.Embedding, [1, 0, 0], -1));
            Assert.Contains("F32_BLOB(3)", Assert.Throws<InvalidOperationException>(() => context.Items.VectorSearch(d => d.Embedding, [1, 0], 1)).Message, StringComparison.Ordinal);
            Assert.Throws<ArgumentException>(() => context.Items.VectorSearch(d => new[] { 1f }, [1, 0, 0], 1));

            await using var without = new Documents(Step.NoIndex);
            Assert.Contains("IsVectorIndex", Assert.Throws<InvalidOperationException>(() => without.Items.VectorSearch(d => d.Embedding, [1, 0, 0], 1)).Message, StringComparison.Ordinal);
        });

    [TursoFact]
    public async Task Migrations_create_change_rename_and_drop_the_index()
        => await RunAsync(
            async context =>
            {
                Assert.Empty(await IndexesAsync(context));

                await MigrateAsync(Step.NoIndex, Step.First);
                await CheckAsync(Step.First, IndexName, "libsql_vector_idx(\"the vector\", 'metric=cosine')");

                await MigrateAsync(Step.First, Step.OtherOptions);
                await CheckAsync(Step.OtherOptions, IndexName, "'metric=cosine', 'max_neighbors=30', 'compress_neighbors=float8')");

                await MigrateAsync(Step.OtherOptions, Step.OtherName);
                await CheckAsync(Step.OtherName, "ix_vindex_renamed", "'metric=cosine')");

                // An index with only another name.
                await MigrateAsync(Step.OtherName, Step.First);
                await CheckAsync(Step.First, IndexName, "'metric=cosine')");

                // A required column: the table is built again, and its indexes with it.
                await context.Items.Where(d => d.Title == null).ExecuteUpdateAsync(s => s.SetProperty(d => d.Title, ""));
                await MigrateAsync(Step.First, Step.Rebuilt);
                await CheckAsync(Step.Rebuilt, IndexName, "'metric=cosine')");

                await MigrateAsync(Step.Rebuilt, Step.NoIndex);
                Assert.Empty(await IndexesAsync(context));
                Assert.Equal(5, await context.Items.CountAsync());

                async Task CheckAsync(Step step, string name, string sql)
                {
                    var indexes = await IndexesAsync(context);
                    if (HasIndexes)
                    {
                        Assert.Equal(2, indexes.Count);
                        Assert.Contains(sql, indexes[name], StringComparison.Ordinal);
                    }
                    else
                    {
                        Assert.Empty(indexes);
                    }

                    await using var current = new Documents(step);
                    Assert.Equal(["a", "b"], await current.Items.VectorSearch(d => d.Embedding, [1, 0, 0], 2).Select(d => d.Code).ToListAsync());
                }
            },
            Step.NoIndex);

    // As an application does: the operations come from the difference between the two models.
    private static async Task MigrateAsync(Step from, Step to)
    {
        await using var source = new Documents(from);
        await using var target = new Documents(to);
        var model = target.GetService<IDesignTimeModel>().Model;
        var operations = target.GetService<IMigrationsModelDiffer>()
            .GetDifferences(source.GetService<IDesignTimeModel>().Model.GetRelationalModel(), model.GetRelationalModel());
        Assert.NotEmpty(operations);
        var commands = target.GetService<IMigrationsSqlGenerator>().Generate(operations, model);
        await target.GetService<IMigrationCommandExecutor>().ExecuteNonQueryAsync(commands, target.GetService<IRelationalConnection>());
    }

    [TursoFact]
    public async Task The_model_has_no_differences_with_itself()
    {
        await using var one = new Documents();
        var model = one.GetService<IDesignTimeModel>().Model.GetRelationalModel();
        Assert.Empty(one.GetService<IMigrationsModelDiffer>().GetDifferences(model, model));
        var drop = Assert.IsType<DropIndexOperation>(new Documents(Step.NoIndex).GetService<IMigrationsModelDiffer>()
            .GetDifferences(model, new Documents(Step.NoIndex).GetService<IDesignTimeModel>().Model.GetRelationalModel())[0]);
        Assert.Equal("cosine", drop["Turso:VectorMetric"]);
    }

    // libSQL keeps a table of its own after the last vector index is gone.
    [TursoFact]
    public async Task A_database_that_had_a_vector_index_is_empty_again()
    {
        await TestUtilities.TursoTestStore.DropAllTablesAsync(TursoTestTarget.ConnectionString);
        await using var context = new Documents();
        try
        {
            Assert.True(await context.Database.EnsureCreatedAsync());
            await DropAsync(context);
            Assert.False(await context.GetService<IRelationalDatabaseCreator>().HasTablesAsync());
            Assert.True(await context.Database.EnsureCreatedAsync());
            Assert.Equal(HasIndexes ? 2 : 0, (await IndexesAsync(context)).Count);
        }
        finally
        {
            await DropAsync(context);
        }
    }

    [TursoFact]
    public async Task Scaffolding_gives_back_the_index()
        => await RunAsync(async context =>
        {
            if (!HasIndexes)
            {
                return;
            }

            await MigrateAsync(Step.First, Step.OtherOptions);
            var code = Scaffold("vindex {documents}", "vindex_authors");
            Assert.Contains("entity.HasIndex(e => e.TheVector, \"ix_vindex_embedding\").IsVectorIndex(VectorMetric.Cosine, 30, VectorCompression.Float8);", code, StringComparison.Ordinal);
            Assert.Contains("entity.HasIndex(e => e.Place, \"ix_vindex_place\").IsVectorIndex(VectorMetric.L2);", code, StringComparison.Ordinal);
            Assert.Contains("entity.HasIndex(e => e.AuthorId, \"ix_vindex_author\");", code, StringComparison.Ordinal);

            // Without a list of tables, those of the engine are left out.
            Assert.DoesNotContain("shadow", Scaffold(), StringComparison.OrdinalIgnoreCase);

            // An index that IsVectorIndex cannot describe still stops the command, with its name.
            await context.Database.ExecuteSqlRawAsync("CREATE INDEX ix_vindex_partial ON \"vindex {{documents}}\" (libsql_vector_idx(Place)) WHERE AuthorId = 1");
            Assert.Contains("'ix_vindex_partial'", Assert.Throws<NotSupportedException>(() => Scaffold()).Message, StringComparison.Ordinal);
        });

    private static string Scaffold(params string[] tables)
    {
        using var provider = DesignTimeServices();
        using var scope = provider.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IReverseEngineerScaffolder>().ScaffoldModel(
            TursoTestTarget.ConnectionString,
            new DatabaseModelFactoryOptions(tables),
            new ModelReverseEngineerOptions(),
            new ModelCodeGenerationOptions { ContextName = "Generated", SuppressConnectionStringWarning = true }).ContextFile.Code;
    }

    private static ServiceProvider DesignTimeServices()
    {
        var services = new ServiceCollection().AddEntityFrameworkDesignTimeServices();
        new TursoDesignTimeServices().ConfigureDesignTimeServices(services);
        return services.BuildServiceProvider();
    }

    [TursoFact]
    public void A_migration_and_its_snapshot_have_the_index()
    {
        using var context = new Documents(Step.OtherOptions);
        var services = new ServiceCollection().AddEntityFrameworkDesignTimeServices().AddDbContextDesignTimeServices(context);
        new TursoDesignTimeServices().ConfigureDesignTimeServices(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var migration = scope.ServiceProvider.GetRequiredService<IMigrationsScaffolder>().ScaffoldMigration("First", "App");
        Assert.Contains(".Annotation(\"Turso:VectorMetric\", \"cosine\")", migration.MigrationCode, StringComparison.Ordinal);
        Assert.Contains(".Annotation(\"Turso:VectorMaxNeighbors\", 30)", migration.MigrationCode, StringComparison.Ordinal);
        Assert.Contains("IsVectorIndex(", migration.SnapshotCode, StringComparison.Ordinal);
        Assert.Contains("VectorMetric.Cosine, 30, VectorCompression.Float8)", migration.SnapshotCode, StringComparison.Ordinal);
        Assert.DoesNotContain("Turso:Vector", migration.SnapshotCode, StringComparison.Ordinal);
    }

    // The search must find the index in it too.
    [TursoFact]
    public void A_compiled_model_keeps_the_index()
    {
        using var provider = DesignTimeServices();
        using var scope = provider.CreateScope();
        using var context = new Documents();
        var folder = Directory.CreateTempSubdirectory("efturso-model-").FullName;
        try
        {
            var files = scope.ServiceProvider.GetRequiredService<ICompiledModelScaffolder>().ScaffoldModel(
                context.GetService<IDesignTimeModel>().Model,
                folder,
                new CompiledModelCodeGenerationOptions { ContextType = typeof(Documents), ModelNamespace = "Compiled", Language = "C#" });
            var code = string.Concat(files.Select(File.ReadAllText));
            Assert.Contains("AddAnnotation(\"Turso:VectorMetric\", \"cosine\")", code, StringComparison.Ordinal);
            Assert.Contains("AddAnnotation(\"Relational:Name\", \"ix_vindex_embedding\")", code, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
#endif
