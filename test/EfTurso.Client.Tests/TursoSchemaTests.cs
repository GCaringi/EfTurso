using System.Data;
using System.Data.Common;
using System.Net;
using System.Text.Json.Nodes;

namespace EfTurso.Client.Tests;

/// <summary>CommandBehavior.SchemaOnly, GetSchemaTable and GetColumnSchema (#158).</summary>
public class TursoSchemaTests
{
    private const string Described =
        """{"type":"ok","response":{"type":"describe","result":{"params":[],"cols":[{"name":"id","decltype":"INTEGER"},{"name":"name","decltype":"VARCHAR(20)"},{"name":"n","decltype":null}],"is_explain":false,"is_readonly":true}}}""";

    private sealed class Server(string describe) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            var results = JsonNode.Parse(Bodies[^1])!["requests"]!.AsArray().Select(r => (string)r!["type"]! switch
            {
                "describe" => describe,
                var type => $$$"""{"type":"ok","response":{"type":"{{{type}}}"}}""",
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""{"baton":null,"results":[{{string.Join(",", results)}}]}"""),
            };
        }
    }

    private static TursoConnection Open(Server server)
    {
        var connection = new TursoConnection("Server=https://db.example", new HttpClient(new NewStreamHandler(server)));
        connection.Open();
        return connection;
    }

    private static TursoDataReader Reader(string[] columns, string?[]? types, params object?[][] rows)
        => new(columns, types, rows.Select(r => (IReadOnlyList<object?>)r).ToArray());

    // ---- SchemaOnly

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SchemaOnly_asks_for_a_description_and_does_not_run_the_statement(bool async)
    {
        var server = new Server(Described);
        using var connection = Open(server);
        using var command = new TursoCommand("DELETE FROM t RETURNING id, name, 1 AS n", connection);

        using var reader = async
            ? await command.ExecuteReaderAsync(CommandBehavior.SchemaOnly)
            : command.ExecuteReader(CommandBehavior.SchemaOnly);

        Assert.Equal(
            """{"baton":null,"requests":[{"type":"describe","sql":"DELETE FROM t RETURNING id, name, 1 AS n"},{"type":"close"}]}""",
            Assert.Single(server.Bodies));
        Assert.Equal(3, reader.FieldCount);
        Assert.Equal(["id", "name", "n"], Enumerable.Range(0, 3).Select(reader.GetName));
        Assert.Equal([typeof(long), typeof(string), typeof(object)], Enumerable.Range(0, 3).Select(reader.GetFieldType));
        Assert.False(reader.HasRows);
        Assert.False(reader.Read());
        Assert.Equal(-1, reader.RecordsAffected);
    }

    [Fact]
    public void SchemaOnly_can_close_the_connection_with_the_reader()
    {
        using var connection = Open(new Server(Described));
        using var command = new TursoCommand("SELECT 1", connection);

        command.ExecuteReader(CommandBehavior.SchemaOnly | CommandBehavior.CloseConnection).Close();

        Assert.Equal(ConnectionState.Closed, connection.State);
    }

    [Fact]
    public void An_error_of_the_description_is_reported()
    {
        using var connection = Open(new Server("""{"type":"error","error":{"message":"near \"SELEC\": syntax error","code":"SQL_PARSE_ERROR"}}"""));
        using var command = new TursoCommand("SELEC 1", connection);

        var ex = Assert.Throws<HranaException>(() => command.ExecuteReader(CommandBehavior.SchemaOnly));

        Assert.Equal("SQL_PARSE_ERROR", ex.HranaCode);
    }

    [Theory]
    [InlineData("""{"type":"ok","response":{"type":"describe"}}""")]
    [InlineData("""{"type":"ok","response":{"type":"describe","result":{}}}""")]
    [InlineData("""{"type":"ok","response":{"type":"execute","result":{"cols":[],"rows":[]}}}""")]
    public void A_malformed_description_is_a_HranaException(string answer)
    {
        using var connection = Open(new Server(answer));
        using var command = new TursoCommand("SELECT 1", connection);

        Assert.StartsWith(
            "Malformed Hrana response",
            Assert.Throws<HranaException>(() => command.ExecuteReader(CommandBehavior.SchemaOnly)).Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_batch_refuses_SchemaOnly_instead_of_running(bool async)
    {
        var server = new Server(Described);
        using var connection = Open(server);
        using var batch = connection.CreateBatch();
        batch.BatchCommands.Add(new TursoBatchCommand("DELETE FROM t"));

        if (async)
        {
            await Assert.ThrowsAsync<NotSupportedException>(() => batch.ExecuteReaderAsync(CommandBehavior.SchemaOnly));
        }
        else
        {
            Assert.Throws<NotSupportedException>(() => batch.ExecuteReader(CommandBehavior.SchemaOnly));
        }

        Assert.Empty(server.Bodies);
    }

    // ---- the type of a column without rows

    [Theory]
    [InlineData("INT", typeof(long))]
    [InlineData("bigint", typeof(long))]
    [InlineData("VARCHAR(20)", typeof(string))]
    [InlineData("CLOB", typeof(string))]
    [InlineData("DOUBLE PRECISION", typeof(double))]
    [InlineData("FLOAT", typeof(double))]
    [InlineData("blob(16)", typeof(byte[]))]
    [InlineData("FLOATING POINT", typeof(long))] // "INT" wins, as in SQLite
    [InlineData("DECIMAL(10,2)", typeof(object))] // may hold any type
    [InlineData("DATETIME", typeof(object))]
    [InlineData(null, typeof(object))]
    public void Without_rows_the_type_comes_from_the_declared_one(string? declared, Type expected)
    {
        using var reader = Reader(["c"], [declared]);

        Assert.Equal(expected, reader.GetFieldType(0));
    }

    [Fact]
    public void A_first_value_that_is_null_still_gives_object()
    {
        // The next value may be of another type than the declared one: SQLite does not enforce it.
        using var reader = Reader(["c"], ["INT"], [DBNull.Value], ["text"]);

        Assert.Equal(typeof(object), reader.GetFieldType(0));
    }

    // ---- GetColumnSchema and GetSchemaTable

    [Fact]
    public async Task GetColumnSchema_describes_the_columns()
    {
        using var reader = Reader(["id", "total"], ["INTEGER", null], [1L, 2.5]);

        Assert.True(reader.CanGetColumnSchema());
        var columns = reader.GetColumnSchema();

        Assert.Equal(["id", "total"], columns.Select(c => c.ColumnName));
        Assert.Equal([0, 1], columns.Select(c => c.ColumnOrdinal));
        Assert.Equal([typeof(long), typeof(double)], columns.Select(c => c.DataType));
        Assert.Equal(["INTEGER", "Double"], columns.Select(c => c.DataTypeName));
        Assert.All(columns, c => Assert.Null(c.AllowDBNull)); // the server does not say it
        Assert.All(columns, c => Assert.Null(c.IsKey));
        Assert.Equal(typeof(long), columns[0][nameof(DbColumn.DataType)]);
        Assert.Equal(columns.Select(c => c.ColumnName), (await reader.GetColumnSchemaAsync()).Select(c => c.ColumnName));
    }

    [Fact]
    public void GetSchemaTable_has_one_row_per_column()
    {
        using var reader = Reader(["id", "name"], ["INTEGER", "TEXT"]);

        var schema = reader.GetSchemaTable()!;

        Assert.Equal(2, schema.Rows.Count);
        var row = schema.Rows[1];
        Assert.Equal("name", row[SchemaTableColumn.ColumnName]);
        Assert.Equal(1, row[SchemaTableColumn.ColumnOrdinal]);
        Assert.Equal(typeof(string), row[SchemaTableColumn.DataType]);
        Assert.Equal("TEXT", row["DataTypeName"]);
        Assert.Equal(-1, row[SchemaTableColumn.ColumnSize]);
        Assert.Equal(DBNull.Value, row[SchemaTableColumn.AllowDBNull]);
        Assert.Equal(DBNull.Value, row[SchemaTableColumn.IsKey]);
    }

    [Fact]
    public void The_schema_is_the_one_of_the_current_result_set()
    {
        using var reader = new TursoDataReader(
            [new ReaderResultSet(["a"], null, []), new ReaderResultSet(["b", "c"], null, [])], 0);

        Assert.Single(reader.GetColumnSchema());
        reader.NextResult();
        Assert.Equal(2, reader.GetSchemaTable()!.Rows.Count);
    }

    [Fact]
    public void Without_columns_there_is_no_schema_and_a_closed_reader_throws()
    {
        var reader = Reader([], []);
        Assert.Empty(reader.GetColumnSchema());
        Assert.Null(reader.GetSchemaTable());

        reader.Close();
        Assert.Throws<InvalidOperationException>(() => reader.GetColumnSchema());
        Assert.Throws<InvalidOperationException>(() => reader.GetSchemaTable());
    }

    [Fact]
    public void DataTable_Load_works()
    {
        using var reader = Reader(
            ["id", "id", "note", "data"], ["INTEGER", "INTEGER", "TEXT", null],
            [1L, 10L, DBNull.Value, DBNull.Value], [1L, 20L, "x", new byte[] { 1 }]);

        var table = new DataTable();
        table.Load(reader);

        Assert.Equal(2, table.Rows.Count); // the same id twice: nothing says that it is a key
        Assert.Equal(4, table.Columns.Count);
        Assert.Equal([typeof(long), typeof(long), typeof(string), typeof(byte[])], table.Columns.Cast<DataColumn>().Select(c => c.DataType));
        Assert.Equal(20L, table.Rows[1][1]);
        Assert.Equal(DBNull.Value, table.Rows[0]["note"]);
        Assert.Empty(table.PrimaryKey);
    }

    [Theory]
    [InlineData("DECIMAL(10,2)")]
    [InlineData("INTEGER")] // SQLite keeps 2.5 as it is in such a column
    [InlineData(null)]
    public void DataTable_Load_does_not_round_a_column_that_mixes_numbers(string? declared)
    {
        using var reader = Reader(["price"], [declared], [DBNull.Value], [1L], [2.5]);

        var table = new DataTable();
        table.Load(reader);

        Assert.Equal([DBNull.Value, 1L, 2.5], table.Rows.Cast<DataRow>().Select(r => r[0]));
    }

    [Fact]
    public void The_schema_type_comes_from_the_first_value_that_is_not_null()
    {
        using var reader = Reader(["price"], ["DECIMAL(10,2)"], [DBNull.Value], [1.5], [2.5]);

        Assert.Equal(typeof(double), Assert.Single(reader.GetColumnSchema()).DataType);
    }
}
