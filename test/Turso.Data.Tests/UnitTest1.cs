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
