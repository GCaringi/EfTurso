namespace EfTurso.Client.Tests;

public class TursoDataReaderMetadataTests
{
    // Regression for the Fase 6 buffering bug: EF Core's BufferedDataReader (used whenever a
    // retrying execution strategy is configured) calls GetFieldType/GetDataTypeName BEFORE any
    // row is read. The reader must answer from column metadata (decltype), not from the current
    // row value — which used to throw ArgumentOutOfRangeException at position == -1.

    [Fact]
    public void GetFieldType_BeforeAnyRead_WithDeclaredTypes_MapsStorageClasses()
    {
        using var reader = new TursoDataReader(
            new[] { "id", "name", "score", "data" },
            new string?[] { "INTEGER", "TEXT", "REAL", "BLOB" },
            Array.Empty<IReadOnlyList<object?>>());

        Assert.Equal(typeof(long), reader.GetFieldType(0));    // INTEGER  -> long
        Assert.Equal(typeof(string), reader.GetFieldType(1));  // TEXT     -> string
        Assert.Equal(typeof(double), reader.GetFieldType(2));  // REAL     -> double
        Assert.Equal(typeof(byte[]), reader.GetFieldType(3));  // BLOB     -> byte[]
    }

    [Fact]
    public void GetFieldType_BeforeAnyRead_WithoutDeclaredTypes_FallsBackToFirstRowValue()
    {
        using var reader = new TursoDataReader(
            new[] { "a", "b" },
            new string?[] { null, null },
            new IReadOnlyList<object?>[] { new object?[] { 42L, "x" } });

        // No row has been read (position == -1) — types must still be answerable.
        Assert.Equal(typeof(long), reader.GetFieldType(0));
        Assert.Equal(typeof(string), reader.GetFieldType(1));
    }

    [Fact]
    public void GetFieldType_WhenTheFirstValueIsNull_ReturnsObject()
    {
        using var reader = new TursoDataReader(
            new[] { "a", "b" },
            new string?[] { null, "INTEGER" },
            new IReadOnlyList<object?>[] { new object?[] { DBNull.Value, DBNull.Value } });

        Assert.Equal(typeof(object), reader.GetFieldType(0)); // unknown: not typeof(DBNull)
        Assert.Equal(typeof(long), reader.GetFieldType(1));   // the declared type still wins
    }

    [Fact]
    public void GetFieldType_WithNoRows_ReturnsObjectInsteadOfThrowing()
    {
        using var reader = new TursoDataReader(
            new[] { "a" },
            new string?[] { null },
            Array.Empty<IReadOnlyList<object?>>());

        Assert.Equal(typeof(object), reader.GetFieldType(0));
    }

    [Fact]
    public void GetDataTypeName_ReturnsDeclaredType_OrMappedName()
    {
        using var reader = new TursoDataReader(
            new[] { "id", "name" },
            new string?[] { "INTEGER", null },
            new IReadOnlyList<object?>[] { new object?[] { 42L, "x" } });

        Assert.Equal("INTEGER", reader.GetDataTypeName(0)); // declared type wins
        Assert.Equal(typeof(string).Name, reader.GetDataTypeName(1)); // fallback: value type name
    }

    [Fact]
    public void GetFieldType_NonIntegerDeclaredTypes_FallBackToFirstRowValue()
    {
        // BOOLEAN/NUMERIC/DATETIME are stored as INTEGER/REAL/TEXT — infer from the value.
        using var reader = new TursoDataReader(
            new[] { "active", "amount", "created" },
            new string?[] { "BOOLEAN", "NUMERIC", "DATETIME" },
            new IReadOnlyList<object?>[] { new object?[] { 1L, 9.99, "2024-01-01 00:00:00" } });

        Assert.Equal(typeof(long), reader.GetFieldType(0));
        Assert.Equal(typeof(double), reader.GetFieldType(1));
        Assert.Equal(typeof(string), reader.GetFieldType(2));
    }

    private enum Level
    {
        High = 2,
    }

    private enum SmallLevel : byte
    {
        High = 2,
    }

    private enum BigLevel : ulong
    {
        Top = ulong.MaxValue,
    }

    [Fact]
    public void GetFieldValue_reads_enums_and_nullable_enums()
    {
        using var reader = new TursoDataReader(
            new[] { "level", "nothing", "tooBig", "top" },
            null,
            new IReadOnlyList<object?>[] { new object?[] { 2L, DBNull.Value, 300L, -1L } });
        Assert.True(reader.Read());

        Assert.Equal(Level.High, reader.GetFieldValue<Level>(0));
        Assert.Equal(Level.High, reader.GetFieldValue<Level?>(0));
        Assert.Equal(SmallLevel.High, reader.GetFieldValue<SmallLevel?>(0));
        Assert.Equal(BigLevel.Top, reader.GetFieldValue<BigLevel>(3));
        Assert.Equal(BigLevel.Top, reader.GetFieldValue<BigLevel?>(3));
        Assert.Null(reader.GetFieldValue<Level?>(1));

        // A value that the enum cannot hold is refused in the same way with and without the "?".
        Assert.Throws<OverflowException>(() => reader.GetFieldValue<SmallLevel>(2));
        Assert.Throws<OverflowException>(() => reader.GetFieldValue<SmallLevel?>(2));
    }
}
