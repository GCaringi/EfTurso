namespace EfTurso.Client.Tests;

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
