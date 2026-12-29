namespace EfTurso.Client.Tests;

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
