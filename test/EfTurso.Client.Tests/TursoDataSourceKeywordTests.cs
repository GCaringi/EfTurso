namespace EfTurso.Client.Tests;

/// <summary><c>Data Source</c> is a local file (#271), or the address of a server as before.</summary>
public class TursoDataSourceKeywordTests
{
    // A mistake in the address must not become the name of a file.
    [Theory]
    [InlineData("Data Source=my-db-org.turso.io/")]
    [InlineData("Data Source=localhost:8080")]
    [InlineData("Data Source=htps://my-db-org.turso.io")]
    [InlineData("Data Source=file:app.db")]
    [InlineData("Server=app.db")]
    public void A_wrong_address_is_never_a_file(string connectionString)
    {
        using var connection = new TursoConnection(connectionString);
        Assert.Null(connection.LocalPath);
        Assert.ThrowsAny<ArgumentException>(connection.Open);
    }

    [Theory]
    [InlineData("app.db")]
    [InlineData(@"C:\data\app.db")]
    [InlineData("/var/data/app.db")]
    [InlineData(":memory:")]
    public void A_path_is_a_file(string path)
    {
        using var connection = new TursoConnection($"Data Source={path}");
        Assert.Equal(path, connection.DataSource);
        var builder = new TursoConnectionStringBuilder(connection.ConnectionString);
        Assert.Equal(path, builder.DataSource);
        Assert.Equal(path, builder["data source"]);
        Assert.Null(builder.Server);
    }

    [Fact]
    public void The_address_of_a_server_given_as_Data_Source_is_the_Server()
    {
        var builder = new TursoConnectionStringBuilder("Data Source=https://db.turso.io;Token=t");
        Assert.Equal("https://db.turso.io", builder.Server);
        Assert.Null(builder.DataSource);
        Assert.Equal("https://db.turso.io", builder["Data Source"]);
        Assert.True(builder.ContainsKey("Data Source"));
        Assert.True(builder.Remove("Data Source"));
        Assert.Null(builder.Server);
    }

    [Theory]
    [InlineData("Data Source=app.db;Server=https://db.turso.io")]
    [InlineData("Server=https://db.turso.io;Data Source=app.db")]
    public void A_server_and_a_file_together_are_refused(string connectionString)
    {
        using var connection = new TursoConnection(connectionString);
        Assert.Contains("not both", Assert.Throws<ArgumentException>(connection.Open).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_properties_replace_each_other()
    {
        var builder = new TursoConnectionStringBuilder { DataSource = "app.db" };
        builder.Server = "https://db.turso.io";
        Assert.Null(builder.DataSource);
        builder.DataSource = "app.db";
        Assert.Null(builder.Server);
        Assert.Equal("Data Source=app.db", builder.ConnectionString, ignoreCase: true);
    }

    [Fact]
    public void The_client_alone_says_what_opens_a_file()
    {
        using var connection = new TursoConnection("Data Source=never-created.db");
        Assert.Contains("TursoSqliteDataSource", Assert.Throws<InvalidOperationException>(connection.Open).Message, StringComparison.Ordinal);
        Assert.Equal(System.Data.ConnectionState.Closed, connection.State);
        Assert.False(File.Exists("never-created.db"));
    }
}
