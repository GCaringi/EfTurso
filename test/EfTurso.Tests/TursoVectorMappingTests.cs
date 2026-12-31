using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace EfTurso.Tests;

/// <summary>The type of a vector (#281) without a database. The queries are in <c>TursoVectorTests</c>.</summary>
public class TursoVectorMappingTests
{
    public class Document
    {
        public int Id { get; set; }
        public float[] Embedding { get; set; } = [];
    }

    public class Documents : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseTurso("Server=http://localhost:1");

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Document>().Property(d => d.Embedding).HasColumnType("F32_BLOB(3)");
    }

    [Theory]
    [InlineData("F32_BLOB(3)", true, 3)]
    [InlineData(" f32_blob ( 1536 ) ", true, 1536)]
    [InlineData("F32_BLOB", true, null)]
    [InlineData("F32_BLOB(0)", false, null)]
    [InlineData("F32_BLOB(-3)", false, null)]
    [InlineData("F32_BLOB(x)", false, null)]
    [InlineData("F32_BLOB(3", false, null)]
    [InlineData("F32_BLOBS(3)", false, null)]
    [InlineData("F64_BLOB(3)", false, null)]
    [InlineData("BLOB", false, null)]
    [InlineData(null, false, null)]
    public void The_type_of_the_column_is_recognized(string? storeType, bool expected, int? dimensions)
    {
        Assert.Equal(expected, TursoVectorTypeMapping.TryParse(storeType, out var actual));
        Assert.Equal(dimensions, actual);
    }

    [Fact]
    public void Only_a_vector_column_has_the_mapping()
    {
        using var context = new Documents();
        var source = context.GetService<IRelationalTypeMappingSource>();
        Assert.IsType<TursoVectorTypeMapping>(source.FindMapping("F32_BLOB(3)"));
        Assert.IsType<TursoVectorTypeMapping>(source.FindMapping(typeof(float[]), "F32_BLOB(3)"));
        Assert.Equal(typeof(byte[]), source.FindMapping(typeof(byte[]), "F32_BLOB(3)")!.ClrType); // the raw bytes, as before
        Assert.Equal("TEXT", source.FindMapping(typeof(float[]))!.StoreType); // a JSON text, as in the Sqlite provider
    }

    [Fact]
    public void A_value_is_written_and_read_by_value()
    {
        var mapping = new TursoVectorTypeMapping("F32_BLOB(2)");
        Assert.Equal("X'0000803F00002040'", mapping.GenerateSqlLiteral(new[] { 1f, 2.5f }));
        Assert.Contains("1 values", Assert.Throws<InvalidOperationException>(() => mapping.GenerateSqlLiteral(new[] { 1f })).Message, StringComparison.Ordinal);
        Assert.Equal("X'0000803F'", TursoVectorTypeMapping.Default.GenerateSqlLiteral(new[] { 1f }));

        Assert.Equal([1f, 2.5f], TursoVectorTypeMapping.FromBytes([0, 0, 0x80, 0x3F, 0, 0, 0x20, 0x40]));
        Assert.Throws<InvalidCastException>(() => TursoVectorTypeMapping.FromBytes([1, 2, 3, 4, 5]));

        var value = new[] { 1f, float.NaN };
        var copy = (float[])mapping.Comparer.Snapshot(value)!;
        Assert.NotSame(value, copy);
        Assert.True(mapping.Comparer.Equals(value, copy));
        Assert.Equal(mapping.Comparer.GetHashCode(value), mapping.Comparer.GetHashCode(copy));
        copy[0] = 2;
        Assert.False(mapping.Comparer.Equals(value, copy));
        Assert.False(mapping.Comparer.Equals(value, null));
    }
}
