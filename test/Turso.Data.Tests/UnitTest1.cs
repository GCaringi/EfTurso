namespace Turso.Data.Tests;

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
        Assert.Equal(original, builder.ToString());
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
}

public class HranaValueDecodingTests
{
    // Turso Cloud returns BLOB values as UNPADDED base64 (e.g. "AQIDBA" for 4 bytes),
    // while Convert.FromBase64String requires a multiple of 4. Regression for the
    // byte[] concurrency-token conformance failures (see TRANSLATION_STATUS.md Fase 5).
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
