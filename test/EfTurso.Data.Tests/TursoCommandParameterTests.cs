using System.Data;
using System.Data.Common;
using EfTurso.TestInfrastructure;
using Xunit;

namespace EfTurso.Data.Tests;

/// <summary>Parameter names and the connection of a <see cref="TursoCommand" /> fail clearly on bad input (#32).</summary>
public class TursoCommandParameterTests
{
    // Nothing listens here: a validation error must come before any request.
    private const string Unreachable = "Server=http://127.0.0.1:1";

    [Theory]
    [InlineData(":id", "id")]
    [InlineData("@id", "id")]
    [InlineData("$id", "id")]
    [InlineData("id", "id")]
    [InlineData("a:b", "a:b")]
    public void One_prefix_character_is_removed(string parameterName, string expected)
        => Assert.Equal(expected, TursoCommand.NormalizeName(parameterName, 0));

    [Theory]
    [InlineData("@@x", "@x")]
    [InlineData("::x", ":x")]
    [InlineData("$@x", "@x")]
    public void Only_one_prefix_is_removed_so_distinct_names_stay_distinct(string parameterName, string expected)
        => Assert.Equal(expected, TursoCommand.NormalizeName(parameterName, 0));

    [Theory]
    [InlineData("")]
    [InlineData("@")]
    [InlineData(":")]
    [InlineData("$")]
    public void A_parameter_without_a_name_is_rejected_with_its_index(string parameterName)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => TursoCommand.NormalizeName(parameterName, 3));

        Assert.Contains("index 3", ex.Message, StringComparison.Ordinal);
        Assert.Contains("positional", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildNamedArgs_maps_every_parameter_and_rejects_an_unnamed_one()
    {
        var command = new TursoCommand();
        command.Parameters.Add(new TursoParameter { ParameterName = "@a", Value = 1L });
        command.Parameters.Add(new TursoParameter { ParameterName = ":b", Value = "x" });

        Assert.Equal(["a", "b"], command.BuildNamedArgs().Select(a => a.Name));

        command.Parameters.Add(new TursoParameter { Value = 2L }); // a positional '?'
        var ex = Assert.Throws<InvalidOperationException>(() => command.BuildNamedArgs());
        Assert.Contains("index 2", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Executing_a_command_with_an_unnamed_parameter_fails_before_any_request()
    {
        using var connection = new TursoConnection(Unreachable);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT ?";
        command.Parameters.Add(new TursoParameter { Value = 1L });

        // InvalidOperationException, not the HttpRequestException the unreachable server would give.
        Assert.Throws<InvalidOperationException>(() => command.ExecuteScalar());
    }

    [Fact]
    public async Task The_async_path_rejects_an_unnamed_parameter_too()
    {
        using var connection = new TursoConnection(Unreachable);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT ?";
        command.Parameters.Add(new TursoParameter { Value = 1L });

        await Assert.ThrowsAsync<InvalidOperationException>(() => command.ExecuteScalarAsync());
    }

    [TursoFact]
    public void A_named_parameter_binds_with_any_of_the_three_prefixes()
    {
        using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        connection.Open();

        foreach (var (name, sql) in new[] { (":v", "SELECT :v"), ("@v", "SELECT @v"), ("$v", "SELECT $v"), ("v", "SELECT :v") })
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.Add(new TursoParameter { ParameterName = name, Value = 7L });

            Assert.Equal(7L, command.ExecuteScalar());
        }
    }

    // ---- connection setter

    [Fact]
    public void The_connection_setter_rejects_a_connection_of_another_provider()
    {
        DbCommand command = new TursoCommand();

        var ex = Assert.Throws<ArgumentException>(() => command.Connection = new ForeignConnection());
        Assert.Contains(nameof(TursoConnection), ex.Message, StringComparison.Ordinal);
        Assert.Null(command.Connection);
    }

    [Fact]
    public void The_connection_setter_accepts_a_Turso_connection_and_null()
    {
        using var connection = new TursoConnection(Unreachable);
        DbCommand command = new TursoCommand();

        command.Connection = connection;
        Assert.Same(connection, command.Connection);
        Assert.Same(connection, ((TursoCommand)command).Connection);

        command.Connection = null;
        Assert.Null(command.Connection);
    }

    private sealed class ForeignConnection : DbConnection
    {
        [System.Diagnostics.CodeAnalysis.AllowNull]
        public override string ConnectionString { get; set; } = string.Empty;
        public override string Database => string.Empty;
        public override string DataSource => string.Empty;
        public override string ServerVersion => string.Empty;
        public override ConnectionState State => ConnectionState.Closed;
        public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();
        public override void Close() { }
        public override void Open() => throw new NotSupportedException();
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();
        protected override DbCommand CreateDbCommand() => throw new NotSupportedException();
    }
}
