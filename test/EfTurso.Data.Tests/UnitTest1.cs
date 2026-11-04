namespace EfTurso.Data.Tests;

public class TursoConnectionStringBuilderTests
{
    [Fact]
    public void Parse_ServerOnly_SetsServer()
    {
        var builder = new TursoConnectionStringBuilder("Server=https://db-org.turso.io");
        Assert.Equal("https://db-org.turso.io", builder.Server);
    }

    [Fact]
    public void Parse_FullConnectionString_ParsesAll()
    {
        var builder = new TursoConnectionStringBuilder(
            "Server=https://db-org.turso.io;Token=my-token;Database=test-db");
        Assert.Equal("https://db-org.turso.io", builder.Server);
        Assert.Equal("my-token", builder.Token);
        Assert.Equal("test-db", builder.Database);
    }

    [Fact]
    public void ToString_RoundTrips()
    {
        var original = "Server=https://db-org.turso.io;Token=abc123";
        var builder = new TursoConnectionStringBuilder(original);
        Assert.Equal(original, builder.ConnectionString);
    }

    [Fact]
    public void ToString_MasksTheToken_ConnectionStringKeepsIt()
    {
        var builder = new TursoConnectionStringBuilder("Server=https://db-org.turso.io;Token=secret-jwt-token");

        Assert.DoesNotContain("secret-jwt-token", builder.ToString());
        Assert.Contains("Server=https://db-org.turso.io", builder.ToString());
        Assert.Contains("secret-jwt-token", builder.ConnectionString);
    }

    [Fact]
    public void ToString_WithoutToken_IsTheConnectionString()
    {
        var builder = new TursoConnectionStringBuilder("Server=https://db-org.turso.io");
        Assert.Equal("Server=https://db-org.turso.io", builder.ToString());
    }

    [Theory]
    [InlineData("Server=https://db-org.turso.io;Tokem=abc")]
    [InlineData("Server=https://db-org.turso.io;Foo=bar")]
    [InlineData("Server=https://db-org.turso.io;Token")]
    public void Parse_UnknownKeyOrSegmentWithoutEquals_Throws(string connectionString)
        => Assert.Throws<ArgumentException>(() => new TursoConnectionStringBuilder(connectionString));

    [Fact]
    public void Indexer_UnknownKey_Throws()
    {
        var builder = new TursoConnectionStringBuilder();
        Assert.Throws<ArgumentException>(() => builder["Tokem"] = "abc");
    }

    [Fact]
    public void Parse_Synonyms_AreAccepted_CaseInsensitively()
    {
        var builder = new TursoConnectionStringBuilder("data source=https://db-org.turso.io;AUTHTOKEN=abc");
        Assert.Equal("https://db-org.turso.io", builder.Server);
        Assert.Equal("abc", builder.Token);
    }

    [Fact]
    public void Values_CanBeQuoted_SoSemicolonsSurvive()
    {
        var builder = new TursoConnectionStringBuilder { Server = "https://db-org.turso.io", Token = "a;b=c" };

        var roundTripped = new TursoConnectionStringBuilder(builder.ConnectionString);

        Assert.Equal("a;b=c", roundTripped.Token);
        Assert.Equal("https://db-org.turso.io", roundTripped.Server);
    }

    [Fact]
    public void Setters_NullRemovesTheValue()
    {
        var builder = new TursoConnectionStringBuilder("Server=https://db-org.turso.io;Token=abc");
        builder.Token = null;
        Assert.Null(builder.Token);
        Assert.Equal("Server=https://db-org.turso.io", builder.ConnectionString);
    }

    [Fact]
    public void Default_PropertiesAreNull()
    {
        var builder = new TursoConnectionStringBuilder();
        Assert.Null(builder.Server);
        Assert.Null(builder.Token);
        Assert.Null(builder.Database);
    }
}

public class TursoConnectionTests
{
    [Fact]
    public void DefaultConstructor_StateIsClosed()
    {
        using var conn = new TursoConnection();
        Assert.Equal(System.Data.ConnectionState.Closed, conn.State);
    }

    [Fact]
    public void ConstructorWithConnectionString_SetsConnectionString()
    {
        var conn = new TursoConnection("Server=https://db-org.turso.io");
        Assert.Equal("Server=https://db-org.turso.io", conn.ConnectionString);
    }

    private const string Token = "secret-jwt-token";

    [Theory]
    [InlineData("Server=https://db-org.turso.io;Token=secret-jwt-token", "db-org.turso.io")]
    [InlineData("Server=libsql://db-org.turso.io;Token=secret-jwt-token", "db-org.turso.io")]
    [InlineData("Server=http://localhost:8080;Token=secret-jwt-token", "localhost")]
    public void DataSource_ReturnsHostOnly_NeverTheToken(string connectionString, string expectedHost)
    {
        using var conn = new TursoConnection(connectionString);
        Assert.Equal(expectedHost, conn.DataSource);
        Assert.DoesNotContain(Token, conn.DataSource);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Token=secret-jwt-token")]
    [InlineData("Server=not a uri;Token=secret-jwt-token")]
    public void DataSource_WithoutUsableServer_IsEmpty_NeverTheToken(string? connectionString)
    {
        using var conn = new TursoConnection(connectionString);
        Assert.Equal(string.Empty, conn.DataSource);
    }

    [Fact]
    public void MalformedConnectionString_PropertiesDoNotThrow_OpenDoes()
    {
        using var conn = new TursoConnection("Server=https://db-org.turso.io;Tokem=secret-jwt-token");

        Assert.Equal(string.Empty, conn.DataSource);
        Assert.Equal(string.Empty, conn.Database);
        Assert.Throws<ArgumentException>(() => conn.Open());
    }

    [Fact]
    public void DataSource_ReflectsConnectionStringChanges()
    {
        using var conn = new TursoConnection("Server=https://one.turso.io;Token=secret-jwt-token");
        Assert.Equal("one.turso.io", conn.DataSource);

        conn.ConnectionString = "Server=https://two.turso.io;Token=secret-jwt-token";
        Assert.Equal("two.turso.io", conn.DataSource);
    }

    [Fact]
    public void Database_ReturnsConfiguredName_OrEmpty()
    {
        using var named = new TursoConnection("Server=https://db-org.turso.io;Token=secret-jwt-token;Database=blog");
        using var unnamed = new TursoConnection("Server=https://db-org.turso.io;Token=secret-jwt-token");

        Assert.Equal("blog", named.Database);
        Assert.Equal(string.Empty, unnamed.Database);
    }
}

public class HranaValueDecodingTests
{
    // Turso Cloud returns BLOB values as UNPADDED base64 (e.g. "AQIDBA" for 4 bytes),
    // while Convert.FromBase64String requires a multiple of 4. Regression for the
    // byte[] concurrency-token conformance failures.
    [Theory]
    [InlineData("AQIDBA", new byte[] { 0x01, 0x02, 0x03, 0x04 })]   // unpadded (as Turso sends it)
    [InlineData("AQIDBA==", new byte[] { 0x01, 0x02, 0x03, 0x04 })] // padded (as we send it)
    [InlineData("AAECAwQ=", new byte[] { 0x00, 0x01, 0x02, 0x03, 0x04 })]
    [InlineData("", new byte[0])]
    public void DecodeValue_Blob_HandlesPaddedAndUnpaddedBase64(string base64, byte[] expected)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(
            $$"""{"type":"blob","base64":"{{base64}}"}""");
        var decoded = HranaHttpClient.DecodeValue(doc.RootElement);
        Assert.Equal(expected, Assert.IsType<byte[]>(decoded));
    }

    [Fact]
    public void PadBase64_LeavesPaddedInputUntouched()
    {
        Assert.Equal("AQIDBA==", HranaHttpClient.PadBase64("AQIDBA=="));
        Assert.Equal("AAECAwQ=", HranaHttpClient.PadBase64("AAECAwQ="));
    }
}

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
}
