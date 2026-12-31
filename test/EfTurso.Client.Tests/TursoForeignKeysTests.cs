using System.Net;
using System.Text.Json;

namespace EfTurso.Client.Tests;

/// <summary>
/// The foreign keys are enforced on every server. libSQL does it by itself, and gets nothing about them (#330). The new
/// engine of Turso leaves them off on each new stream, so the client turns them on in the same request that opens the
/// stream, unless it only reads (#327).
/// </summary>
public class TursoForeignKeysTests
{
    private const string Pragma = "PRAGMA foreign_keys=ON";

    private sealed class Server : HttpMessageHandler
    {
        private const string Failed = """{"type":"error","error":{"message":"refused","code":"SQLITE_ERROR"}}""";

        public List<string[]> Requests { get; } = [];

        // The statement to refuse, if any.
        public string? Refuse { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var sent = body.RootElement.GetProperty("requests").EnumerateArray()
                .Select(r => r.GetProperty("type").GetString() is "execute" ? r.GetProperty("stmt").GetProperty("sql").GetString()! : r.GetProperty("type").GetString()!)
                .ToArray();
            Requests.Add(sent);

            var results = sent.Select((s, i) => s == Refuse ? Failed : s switch
            {
                "close" => """{"type":"ok","response":{"type":"close"}}""",
                "sequence" => """{"type":"ok","response":{"type":"sequence"}}""",
                "get_autocommit" => """{"type":"ok","response":{"type":"get_autocommit","is_autocommit":false}}""",
                // The position tells the answers apart.
                _ => """{"type":"ok","response":{"type":"execute","result":{"cols":[],"rows":[],"affected_row_count":""" + i + ""","last_insert_rowid":null}}}""",
            });
            var baton = sent[^1] == "close" ? "null" : "\"b\"";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""{"baton":{{baton}},"results":[{{string.Join(",", results)}}]}"""),
            };
        }
    }

    // turso:// is an address of the new engine.
    private static TursoConnection Open(Server server, string connectionString = "Server=turso://db.example")
    {
        var connection = new TursoConnection(connectionString, new HttpClient(server));
        connection.Open();
        return connection;
    }

    private static int Run(TursoConnection connection, string sql, TursoTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        return command.ExecuteNonQuery();
    }

    [Theory]
    [InlineData("Server=https://db.example", null)]
    [InlineData("Server=libsql://db.example", null)]
    [InlineData("Data Source=https://db.example", null)]
    [InlineData("Server=turso://db.example", Pragma)]
    [InlineData("Data Source=TURSO://db.example", Pragma)]
    [InlineData("Server=https://db.example;Foreign Keys=True", Pragma)]
    [InlineData("Server=https://db.example;Foreign Keys=False", "PRAGMA foreign_keys=OFF")]
    [InlineData("Server=turso://db.example;Foreign Keys=False", "PRAGMA foreign_keys=OFF")]
    public void Only_the_new_engine_or_the_connection_string_brings_the_statement(string connectionString, string? pragma)
    {
        var server = new Server();
        using var connection = Open(server, connectionString);
        string[] first = pragma is null ? [] : [pragma];

        Assert.Equal(first.Length, Run(connection, "DELETE FROM t")); // the result is the one of the statement
        using (var transaction = (TursoTransaction)connection.BeginTransaction())
        {
            Assert.Equal(first.Length + 1, Run(connection, "DELETE FROM u", transaction));
            transaction.Commit();
        }

        Assert.Equal([.. first, "DELETE FROM t", "close"], server.Requests[0]);
        Assert.Equal([.. first, "BEGIN", "DELETE FROM u", "get_autocommit"], server.Requests[1]);
        Assert.Equal(["COMMIT", "close"], server.Requests[2]);
    }

    private sealed class Engine(bool off) : LocalEngine
    {
        public override bool ServerLeavesForeignKeysOff => off;

        public override ITursoClient Open(string path, TursoOpenMode mode, bool foreignKeys) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void The_engine_of_the_connection_decides_also_when_it_is_already_open(bool off, bool open)
    {
        var server = new Server();
        using var connection = new TursoConnection("Server=https://db.example", new HttpClient(server));
        if (open)
        {
            connection.Open();
        }

        connection.Engine = new Engine(off); // what UseTurso and UseTursoDatabase do with a connection of the application
        if (!open)
        {
            connection.Open();
        }

        Run(connection, "DELETE FROM t");

        Assert.Equal(off ? [Pragma, "DELETE FROM t", "close"] : ["DELETE FROM t", "close"], server.Requests[0]);
    }

    [Fact]
    public void Every_write_outside_a_transaction_turns_them_on_and_the_result_is_the_one_of_the_statement()
    {
        var server = new Server();
        using var connection = Open(server);

        Assert.Equal(1, Run(connection, "DELETE FROM t"));
        Run(connection, "DELETE FROM u");

        Assert.Equal([Pragma, "DELETE FROM t", "close"], server.Requests[0]);
        Assert.Equal([Pragma, "DELETE FROM u", "close"], server.Requests[1]);
    }

    [Theory]
    [InlineData("SELECT * FROM t", false)]
    [InlineData("-- DELETE\nVALUES (1)", false)]
    [InlineData("WITH a AS (SELECT 1) SELECT * FROM a", false)]
    [InlineData("SELECT * FROM pragma_foreign_keys", true)]
    [InlineData("PRAGMA foreign_keys", true)]
    [InlineData("WITH a AS (SELECT 1) INSERT INTO t SELECT * FROM a", true)]
    [InlineData("INSERT INTO t VALUES (1) RETURNING id", true)]
    [InlineData("REPLACE INTO t VALUES (1)", true)]
    [InlineData("DROP TABLE t", true)]
    [InlineData("EXPLAIN SELECT 1", true)]
    public void Only_a_request_that_reads_goes_without_them(string sql, bool sent)
    {
        var server = new Server();
        using var connection = Open(server);

        Assert.Equal(sent ? 1 : 0, Run(connection, sql)); // the result is still the one of the statement

        Assert.Equal(sent ? [Pragma, sql, "close"] : [sql, "close"], server.Requests[0]);
    }

    [Fact]
    public void A_transaction_that_begins_with_a_query_turns_them_on()
    {
        var server = new Server();
        using var connection = Open(server);
        using var transaction = (TursoTransaction)connection.BeginTransaction();

        Run(connection, "SELECT 1", transaction);

        Assert.Equal([Pragma, "BEGIN", "SELECT 1", "get_autocommit"], server.Requests[0]);
    }

    [Fact]
    public void A_transaction_turns_them_on_once_before_its_BEGIN()
    {
        var server = new Server();
        using var connection = Open(server);
        using var transaction = (TursoTransaction)connection.BeginTransaction();

        Assert.Equal(2, Run(connection, "DELETE FROM t", transaction));
        Run(connection, "DELETE FROM u", transaction);
        transaction.Commit();

        Assert.Equal([Pragma, "BEGIN", "DELETE FROM t", "get_autocommit"], server.Requests[0]);
        Assert.Equal(["DELETE FROM u", "get_autocommit"], server.Requests[1]);
        Assert.Equal(["COMMIT", "close"], server.Requests[2]);
    }

    [Fact]
    public void An_immediate_transaction_turns_them_on_before_its_BEGIN()
    {
        var server = new Server();
        using var connection = Open(server);
        using var transaction = connection.BeginImmediateTransaction();

        Assert.Equal([Pragma, "BEGIN IMMEDIATE", "get_autocommit"], server.Requests[0]);
    }

    [Fact]
    public void A_refused_immediate_transaction_reports_the_error_of_its_BEGIN()
    {
        var server = new Server { Refuse = "BEGIN IMMEDIATE" };
        using var connection = Open(server);

        Assert.Equal("SQLITE_ERROR", Assert.Throws<HranaException>(() => connection.BeginImmediateTransaction()).HranaCode);

        server.Refuse = null;
        Run(connection, "DELETE FROM t"); // the connection still works
    }

    [Fact]
    public void A_server_that_refuses_to_turn_them_on_is_an_error()
    {
        var server = new Server { Refuse = Pragma };
        using var connection = Open(server);

        Assert.Throws<HranaException>(() => Run(connection, "DELETE FROM t"));
    }

    [TursoTheory]
    [InlineData("plain")]
    [InlineData("streaming")]
    [InlineData("batch")]
    [InlineData("script")]
    [InlineData("transaction")]
    [InlineData("immediate")]
    [InlineData("returning")]
    [InlineData("with")]
    [InlineData("query and write")]
    [InlineData("transaction after a query")]
    public async Task The_server_refuses_a_row_that_refers_to_nothing(string how)
    {
        var id = Guid.NewGuid().ToString("N");
        var (parent, child) = ("fkp_" + id, "fkc_" + id);
        await using var connection = new TursoConnection(TursoTestTarget.ClientConnectionString + (how == "streaming" ? ";Streaming=true" : ""));
        await connection.OpenAsync();
        Run(connection, $"CREATE TABLE {parent} (id INTEGER PRIMARY KEY)");
        Run(connection, $"CREATE TABLE {child} (id INTEGER PRIMARY KEY, p INTEGER REFERENCES {parent}(id) ON DELETE CASCADE)");
        try
        {
            var orphan = $"INSERT INTO {child} VALUES (1, 99)";
            var error = Assert.Throws<HranaException>(() =>
            {
                switch (how)
                {
                    case "streaming":
                        using (var command = connection.CreateCommand())
                        {
                            command.CommandText = orphan + " RETURNING id";
                            using var reader = command.ExecuteReader();
                            while (reader.Read())
                            {
                            }
                        }

                        break;
                    case "batch":
                        using (var batch = connection.CreateBatch())
                        {
                            var command = batch.CreateBatchCommand();
                            command.CommandText = orphan;
                            batch.BatchCommands.Add(command);
                            batch.ExecuteNonQuery();
                        }

                        break;
                    case "query and write":
                        using (var batch = connection.CreateBatch())
                        {
                            foreach (var sql in new[] { "SELECT 1", orphan })
                            {
                                var command = batch.CreateBatchCommand();
                                command.CommandText = sql;
                                batch.BatchCommands.Add(command);
                            }

                            batch.ExecuteNonQuery();
                        }

                        break;
                    case "returning":
                        using (var command = connection.CreateCommand())
                        {
                            command.CommandText = orphan + " RETURNING id";
                            command.ExecuteScalar();
                        }

                        break;
                    case "with":
                        Run(connection, $"WITH a AS (SELECT 1 AS id, 99 AS p) INSERT INTO {child} SELECT id, p FROM a");
                        break;
                    case "transaction after a query":
                        using (var transaction = (TursoTransaction)connection.BeginTransaction())
                        {
                            Run(connection, "SELECT 1", transaction); // reads no table, so a write of another test cannot lock it out
                            Run(connection, orphan, transaction);
                        }

                        break;
                    case "script":
                        Run(connection, $"DELETE FROM {child}; {orphan};");
                        break;
                    case "transaction" or "immediate":
                        using (var transaction = how == "immediate" ? connection.BeginImmediateTransaction() : (TursoTransaction)connection.BeginTransaction())
                        {
                            Run(connection, orphan, transaction);
                        }

                        break;
                    default:
                        Run(connection, orphan);
                        break;
                }
            });
            Assert.Contains("FOREIGN KEY", error.Message, StringComparison.OrdinalIgnoreCase);

            // The cascade of the database works too.
            Run(connection, $"INSERT INTO {parent} VALUES (1)");
            Run(connection, $"INSERT INTO {child} VALUES (1, 1)");
            Run(connection, $"DELETE FROM {parent}");
            using var count = connection.CreateCommand();
            count.CommandText = $"SELECT COUNT(*) FROM {child}";
            Assert.Equal(0L, count.ExecuteScalar());
        }
        finally
        {
            Run(connection, $"DROP TABLE {child}");
            Run(connection, $"DROP TABLE {parent}");
        }
    }
}
