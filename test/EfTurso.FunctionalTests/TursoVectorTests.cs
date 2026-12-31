#pragma warning disable EF1001 // the design-time services of the provider are internal API

using EfTurso.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Scaffolding;
using Microsoft.Extensions.DependencyInjection;

namespace EfTurso.FunctionalTests;

/// <summary>
/// Vectors (#281): a <c>float[]</c> in a column <c>F32_BLOB(n)</c> and the distances in LINQ. A SQLite file stores them, but has no
/// functions for them.
/// </summary>
[Collection("Cloud")]
[Trait("Category", "CloudSmoke")]
public class TursoVectorTests
{
    private const string Table = "vector_documents";

    private sealed class Document
    {
        public int Id { get; set; }
        public float[] Embedding { get; set; } = [];
        public float[]? Summary { get; set; }
        public float[]? Json { get; set; } // without a column type: a JSON text, as in the Sqlite provider
    }

    private sealed class Documents : DbContext
    {
        public DbSet<Document> Items => Set<Document>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseTurso(TursoTestTarget.ConnectionString);

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Document>(b =>
            {
                b.ToTable(Table).Property(d => d.Id).ValueGeneratedNever();
                b.Property(d => d.Embedding).HasColumnType("F32_BLOB(3)");
                b.Property(d => d.Summary).HasColumnType("F32_BLOB(2)");
                b.HasData(new Document { Id = 1, Embedding = [1, 0, 0], Summary = [1.5f, -2], Json = [1, 0, 0] });
            });
    }

    private static async Task RunAsync(Func<Documents, Task> test)
    {
        await using var context = new Documents();
        await context.Database.ExecuteSqlRawAsync($"DROP TABLE IF EXISTS {Table}");
        try
        {
            await context.Database.ExecuteSqlRawAsync(context.Database.GenerateCreateScript());
            context.Items.AddRange(
                new Document { Id = 2, Embedding = [0.9f, 0.1f, 0], Summary = null, Json = [0, 2, 0] },
                new Document { Id = 3, Embedding = [0, 1, 0], Summary = [3, 4], Json = null },
                new Document { Id = 4, Embedding = [-1, 0, 0], Summary = [float.MaxValue, float.Epsilon], Json = [1, 1, 1] });
            await context.SaveChangesAsync();
            context.ChangeTracker.Clear();
            await test(context);
        }
        finally
        {
            await context.Database.ExecuteSqlRawAsync($"DROP TABLE IF EXISTS {Table}");
        }
    }

    [TursoFact]
    public async Task Vectors_are_stored_and_read()
        => await RunAsync(async context =>
        {
            var items = await context.Items.OrderBy(d => d.Id).ToListAsync();
            Assert.Equal([1f, 0f, 0f], items[0].Embedding);
            Assert.Equal([1.5f, -2f], items[0].Summary!);
            Assert.Equal([0.9f, 0.1f, 0f], items[1].Embedding);
            Assert.Null(items[1].Summary);
            Assert.Equal([float.MaxValue, float.Epsilon], items[3].Summary!);
            Assert.Equal(
                ["blob 12", "blob 12", "blob 12", "blob 12"],
                await context.Database.SqlQueryRaw<string>($"SELECT typeof(Embedding) || ' ' || length(Embedding) AS Value FROM {Table}").ToListAsync());

            // A number changed in place is a change, and nothing else is.
            Assert.False(context.ChangeTracker.HasChanges());
            items[0].Embedding[1] = 5;
            Assert.Equal(1, await context.SaveChangesAsync());
            var changed = new[] { 1f, 5f, 0f };
            Assert.Equal([1], await context.Items.Where(d => d.Embedding == changed).Select(d => d.Id).ToListAsync());

            await context.Items.Where(d => d.Id == 2).ExecuteUpdateAsync(s => s.SetProperty(d => d.Summary, new[] { 7f, 8f }));
            var summary = await context.Items.Where(d => d.Id == 2).Select(d => d.Summary).SingleAsync();
            Assert.Equal([7f, 8f], summary!);
        });

    // No engine checks it when the row is written: a search would fail later, for every row.
    [TursoFact]
    public async Task A_vector_with_another_number_of_values_is_refused()
        => await RunAsync(async context =>
        {
            context.Add(new Document { Id = 5, Embedding = [1, 2] });
            var error = await Assert.ThrowsAnyAsync<Exception>(() => context.SaveChangesAsync());
            Assert.Contains("The vector has 2 values, and the column has the type F32_BLOB(3)", error.ToString(), StringComparison.Ordinal);
            context.ChangeTracker.Clear();

            var question = new[] { 1f, 2f };
            error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => context.Items.OrderBy(d => EF.Functions.VectorDistanceCosine(d.Embedding, question)).ToListAsync());
            Assert.Contains("F32_BLOB(3)", error.Message, StringComparison.Ordinal);
            Assert.Equal(4, await context.Items.CountAsync());
        });

    [TursoFact]
    public async Task Distances_order_and_filter_the_rows()
        => await RunAsync(async context =>
        {
            var question = new[] { 1f, 0f, 0f };
            var nearest = context.Items.OrderBy(d => EF.Functions.VectorDistanceCosine(d.Embedding, question)).Select(d => d.Id);
            if (TursoTestTarget.IsSqlite)
            {
                var error = await Assert.ThrowsAsync<TursoException>(() => nearest.ToListAsync());
                Assert.Contains("SQLite has no vector functions", error.Message, StringComparison.Ordinal);
                return;
            }

            Assert.Equal([1, 2, 3, 4], await nearest.ToListAsync());
            Assert.Equal([1, 2], await nearest.Take(2).ToListAsync());
            Assert.Equal([1, 2], await context.Items.Where(d => EF.Functions.VectorDistanceCosine(question, d.Embedding) < 0.5)
                .OrderBy(d => d.Id).Select(d => d.Id).ToListAsync());

            var distances = await context.Items.OrderBy(d => d.Id).Select(d => new
            {
                Cosine = EF.Functions.VectorDistanceCosine(d.Embedding, question),
                L2 = EF.Functions.VectorDistanceL2(d.Embedding, new[] { 0f, 1f, 0f }),
            }).ToListAsync();
            Near([0, 1 - (0.9 / Math.Sqrt(0.82)), 1, 2], distances.Select(d => d.Cosine));
            Near([Math.Sqrt(2), Math.Sqrt(1.62), 0, Math.Sqrt(2)], distances.Select(d => d.L2));

            // Two columns, and a column that is a JSON text.
            Assert.Equal([2, 3, 4], await context.Items.Where(d => d.Id == 1)
                .SelectMany(d => context.Items.Where(o => o.Id != d.Id), (d, o) => new { o.Id, Distance = EF.Functions.VectorDistanceL2(o.Embedding, d.Embedding) })
                .OrderBy(r => r.Distance).Select(r => r.Id).ToListAsync());
            Assert.Equal([1, 4, 2], await context.Items.Where(d => d.Json != null)
                .OrderBy(d => EF.Functions.VectorDistanceCosine(d.Json, question)).Select(d => d.Id).ToListAsync());
#if TURSO_DATABASE
            Near([-1, -0.9, 0, 1], await context.Items.OrderBy(d => d.Id)
                .Select(d => EF.Functions.VectorDistanceDot(d.Embedding, question)).ToListAsync());
#endif
        });

    // The engines stop the whole query when one vector is NULL.
    [TursoFact]
    public async Task A_row_without_a_vector_has_no_distance()
        => await RunAsync(async context =>
        {
            var question = new[] { 3f, 4f };
            var query = context.Items.OrderBy(d => d.Id).Select(d => (double?)EF.Functions.VectorDistanceL2(d.Summary, question));
            if (TursoTestTarget.IsSqlite)
            {
                await Assert.ThrowsAsync<TursoException>(() => query.ToListAsync());
                return;
            }

            var distances = await query.Take(3).ToListAsync();
            Near([Math.Sqrt(38.25), 0], [distances[0]!.Value, distances[2]!.Value]);
            Assert.Null(distances[1]);
            Assert.Equal([3, 1], await context.Items.Where(d => d.Summary != null)
                .OrderBy(d => EF.Functions.VectorDistanceL2(d.Summary, question)).Select(d => d.Id).Take(2).ToListAsync());

            question = null;
            Assert.Equal([null, null, null, null], await query.ToListAsync());
        });

    [TursoFact]
    public void The_SQL_has_the_condition_only_where_it_is_needed()
    {
        using var context = new Documents();
        var question = new[] { 1f, 0f, 0f };
        var sql = context.Items.OrderBy(d => EF.Functions.VectorDistanceCosine(d.Embedding, question)).Select(d => d.Id).ToQueryString();
        Assert.Contains("ORDER BY vector_distance_cos(\"v\".\"Embedding\", @question)", sql, StringComparison.Ordinal);
        Assert.Contains("X'0000803F0000000000000000'", sql, StringComparison.Ordinal);

        question = [1f, 0f];
        sql = context.Items.Select(d => EF.Functions.VectorDistanceCosine(d.Summary, question)).ToQueryString();
        Assert.Contains("CASE", sql, StringComparison.Ordinal);
    }

    [TursoFact]
    public async Task Scaffolding_gives_back_the_column()
        => await RunAsync(async _ =>
        {
            var services = new ServiceCollection().AddEntityFrameworkDesignTimeServices();
            new TursoDesignTimeServices().ConfigureDesignTimeServices(services);
            await using var provider = services.BuildServiceProvider();
            await using var scope = provider.CreateAsyncScope();
            var model = scope.ServiceProvider.GetRequiredService<IReverseEngineerScaffolder>().ScaffoldModel(
                TursoTestTarget.ConnectionString,
                new DatabaseModelFactoryOptions([Table]),
                new ModelReverseEngineerOptions(),
                new ModelCodeGenerationOptions { ContextName = "Generated", UseNullableReferenceTypes = true, SuppressConnectionStringWarning = true });
            Assert.Contains("public float[] Embedding", Assert.Single(model.AdditionalFiles).Code, StringComparison.Ordinal);
            Assert.Contains(".HasColumnType(\"F32_BLOB(3)\")", model.ContextFile.Code, StringComparison.Ordinal);
        });

    [TursoFact]
    public void A_compiled_model_keeps_the_type()
    {
        var services = new ServiceCollection().AddEntityFrameworkDesignTimeServices();
        new TursoDesignTimeServices().ConfigureDesignTimeServices(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        using var context = new Documents();
        var folder = Directory.CreateTempSubdirectory("efturso-model-").FullName;
        try
        {
            var files = scope.ServiceProvider.GetRequiredService<ICompiledModelScaffolder>().ScaffoldModel(
                context.GetService<IDesignTimeModel>().Model,
                folder,
                new CompiledModelCodeGenerationOptions { ContextType = typeof(Documents), ModelNamespace = "Compiled", Language = "C#", ForNativeAot = true });
            var code = string.Concat(files.Select(File.ReadAllText));
            Assert.Contains("TursoVectorTypeMapping.Default.Clone(", code, StringComparison.Ordinal);
            Assert.Contains("storeTypeName: \"F32_BLOB(3)\"", code, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static void Near(IEnumerable<double> expected, IEnumerable<double> actual)
        => Assert.All(expected.Zip(actual, (e, a) => (e, a)), pair => Assert.Equal(pair.e, pair.a, 0.00001));
}
