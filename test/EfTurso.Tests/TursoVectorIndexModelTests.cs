using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EfTurso.Tests;

/// <summary>Vector indexes in the model (#282): what is refused, and the code of a migration.</summary>
public class TursoVectorIndexModelTests
{
    private sealed class Item
    {
        public int Id { get; set; }
        public float[] Vector { get; set; } = [];
        public int Other { get; set; }
    }

    private sealed class Items(Action<EntityTypeBuilder<Item>> configure) : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseTurso("Server=http://localhost:1").EnableServiceProviderCaching(false);

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Item>(b =>
            {
                b.Property(i => i.Vector).HasColumnType("F32_BLOB(3)");
                configure(b);
            });
    }

    private static string Refused(Action<EntityTypeBuilder<Item>> configure)
    {
        using var context = new Items(configure);
        return Assert.Throws<InvalidOperationException>(() => context.Model).Message;
    }
#if TURSO_DATABASE

    // A model shared with the other provider can have one: it must not become an ordinary index.
    [Fact]
    public void Turso_Database_has_no_vector_indexes()
        => Assert.Contains(
            "Turso Database has no vector indexes",
            Refused(b => b.HasIndex(i => i.Vector).HasAnnotation("Turso:VectorMetric", "cosine")),
            StringComparison.Ordinal);
#else

    [Fact]
    public void What_libSQL_cannot_have_is_refused()
    {
        // The server would crash at the first row.
        Assert.Contains("Item.Vector is unique", Refused(b => b.HasIndex(i => i.Vector).IsUnique().IsVectorIndex()), StringComparison.Ordinal);
        Assert.Contains("has a filter", Refused(b => b.HasIndex(i => i.Vector).HasFilter("Other = 1").IsVectorIndex()), StringComparison.Ordinal);
        Assert.Contains("descending", Refused(b => b.HasIndex(i => i.Vector).IsDescending().IsVectorIndex()), StringComparison.Ordinal);
        Assert.Contains("more than one property", Refused(b => b.HasIndex(i => new { i.Vector, i.Other }).IsVectorIndex()), StringComparison.Ordinal);
        Assert.Contains("type INTEGER", Refused(b => b.HasIndex(i => i.Other).IsVectorIndex()), StringComparison.Ordinal);
        Assert.Contains("F32_BLOB(384)", Refused(b =>
        {
            b.Property(i => i.Vector).HasColumnType("F32_BLOB");
            b.HasIndex(i => i.Vector).IsVectorIndex();
        }), StringComparison.Ordinal);
        Assert.Contains("'my-index'", Refused(b => b.HasIndex(i => i.Vector).HasDatabaseName("my-index").IsVectorIndex()), StringComparison.Ordinal);
        Assert.Contains("HasDatabaseName", Refused(b => b.ToTable("my items").HasIndex(i => i.Vector).IsVectorIndex()), StringComparison.Ordinal);
        Assert.Contains("Float1Bit", Refused(b => b.HasIndex(i => i.Vector).IsVectorIndex(VectorMetric.L2, null, VectorCompression.Float1Bit)), StringComparison.Ordinal);

        using var context = new Items(b => Assert.Throws<ArgumentOutOfRangeException>(() => b.HasIndex(i => i.Vector).IsVectorIndex(maxNeighbors: 0)));
        Assert.NotNull(context.Model);
    }

    [Fact]
    public void The_script_has_the_options()
    {
        using var context = new Items(b => b.HasIndex(i => i.Vector).IsVectorIndex(VectorMetric.L2, 20, VectorCompression.FloatB16));
        Assert.Contains(
            "CREATE INDEX \"IX_Item_Vector\" ON \"Item\" (libsql_vector_idx(\"Vector\", 'metric=l2', 'max_neighbors=20', 'compress_neighbors=floatb16'));",
            context.Database.GenerateCreateScript(),
            StringComparison.Ordinal);

        // The last call counts, whole.
        using var second = new Items(b => b.HasIndex(i => i.Vector).IsVectorIndex(VectorMetric.L2, 20, VectorCompression.FloatB16).IsVectorIndex());
        Assert.Contains("(libsql_vector_idx(\"Vector\", 'metric=cosine'));", second.Database.GenerateCreateScript(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("CREATE INDEX i ON t (libsql_vector_idx(e))", "e", "cosine")]
    [InlineData("CREATE INDEX \"i\" ON \"t (x)\" ( LIBSQL_VECTOR_IDX( \"my col\" , 'metric=l2','type=diskann', 'max_neighbors=20' ) )", "my col", "l2 20")]
    [InlineData("CREATE INDEX i ON t (libsql_vector_idx([e], 'compress_neighbors=float1bit', 'metric = cosine')) -- end", "e", "cosine Float1Bit")]
    [InlineData("CREATE INDEX i ON t (libsql_vector_idx(e)) WHERE a = 1", null, null)]
    [InlineData("CREATE INDEX i ON t (libsql_vector_idx(e, 'alpha=1.2'))", null, null)]
    [InlineData("CREATE INDEX i ON t (libsql_vector_idx(e) DESC)", null, null)]
    [InlineData("CREATE INDEX i ON t (lower(e))", null, null)]
    public void The_text_of_an_index_is_read(string sql, string? column, string? options)
    {
        var parsed = CreateTableParser.ParseVectorIndex(sql);
        Assert.Equal(column, parsed?.Column);
        Assert.Equal(options, parsed is var (_, o)
            ? string.Join(' ', new object?[] { o.Metric.ToString().ToLowerInvariant(), o.MaxNeighbors, o.CompressNeighbors }.Where(p => p is not null))
            : null);
    }
#endif
}
