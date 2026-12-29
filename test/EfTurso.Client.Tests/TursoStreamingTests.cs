using System.Collections.Concurrent;
using System.Data;
using System.IO.Compression;
using System.Net;
using System.Text;

namespace EfTurso.Client.Tests;

/// <summary>
/// Reading rows while they arrive, with <c>Streaming=true</c> (#145). The server is a real HTTP one, so that the tests
/// see what happens when it stops, stalls or cuts the answer.
/// </summary>
public sealed class TursoStreamingTests : IDisposable
{
    private const string Head = """{"baton":"b1","base_url":null}""";
    private const string Begin = """{"type":"step_begin","step":1,"cols":[{"name":"id","decltype":"INTEGER"},{"name":"name","decltype":null}]}""";
    private const string End = """{"type":"step_end","affected_row_count":0,"last_insert_rowid":null}""";
    private const string Buffered =
        """{"baton":null,"results":[{"type":"ok","response":{"type":"execute","result":{"cols":[{"name":"x","decltype":null}],"rows":[[{"type":"text","value":"buffered"}]],"affected_row_count":0,"last_insert_rowid":null}}},{"type":"ok","response":{"type":"close"}}]}""";

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    private readonly HttpListener _listener = new();
    private readonly string _url;
    private readonly BlockingCollection<(string Path, string Body)> _requests = [];
    private readonly ManualResetEventSlim _gate = new();
    private Action<HttpListenerResponse, Action<string>> _cursor = (_, _) => { };

    public TursoStreamingTests()
    {
        var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        _url = $"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}";
        probe.Stop();
        _listener.Prefixes.Add(_url + "/");
        _listener.Start();
        new Thread(Serve) { IsBackground = true }.Start();
    }

    public void Dispose()
    {
        _gate.Set();
        _listener.Close();
    }

    private void Serve()
    {
        while (true)
        {
            HttpListenerContext context;
            try
            {
                context = _listener.GetContext();
            }
            catch (Exception)
            {
                return;
            }

            new Thread(() => Answer(context)) { IsBackground = true }.Start();
        }
    }

    private void Answer(HttpListenerContext context)
    {
        try
        {
            var path = context.Request.Url!.AbsolutePath;
            using (var reader = new StreamReader(context.Request.InputStream))
            {
                _requests.Add((path, reader.ReadToEnd()));
            }

            var response = context.Response;
            response.SendChunked = true;
            void Send(string text)
            {
                response.OutputStream.Write(Encoding.UTF8.GetBytes(text));
                response.OutputStream.Flush();
            }

            if (path == "/v3/cursor")
            {
                _cursor(response, Send);
            }
            else
            {
                Send(NewStreamHandler.WithResult(Buffered));
            }

            response.Close();
        }
        catch (Exception)
        {
            // The client went away, or the test aborted the answer.
        }
    }

    private static string Row(long id, string name = "a")
        => $$$"""{"type":"row","row":[{"type":"integer","value":"{{{id}}}"},{"type":"text","value":"{{{name}}}"}]}""";

    private static string Lines(params string[] lines) => string.Join("\n", lines) + "\n";

    private void Serve(params string[] lines) => _cursor = (_, send) => send(Lines(lines));

    private TursoConnection Open(string extra = ";Streaming=true", HttpClient? client = null)
    {
        var connection = new TursoConnection($"Server={_url};Token=secret{extra}") { HttpClient = client };
        connection.Open();
        return connection;
    }

    private static TursoCommand Command(TursoConnection connection, string sql = "SELECT id, name FROM t", int timeout = 30)
        => new(sql, connection) { CommandTimeout = timeout };

    private static async Task<TursoDataReader> ExecuteAsync(TursoCommand command, bool async, CommandBehavior behavior = CommandBehavior.Default)
        => (TursoDataReader)(async ? await command.ExecuteReaderAsync(behavior) : command.ExecuteReader(behavior));

    private static async Task<bool> ReadAsync(TursoDataReader reader, bool async)
        => async ? await reader.ReadAsync() : reader.Read();

    private (string Path, string Body) NextRequest()
        => _requests.TryTake(out var request, Patience) ? request : throw new TimeoutException("The server received no request.");

    // ---- the normal path

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rows_are_read_before_the_server_has_sent_all_of_them(bool async)
    {
        _cursor = (_, send) =>
        {
            send(Lines(Head, Begin, Row(1)));
            _gate.Wait(Patience);
            send(Lines(Row(2, "b"), End));
        };
        using var connection = Open();
        using var command = Command(connection);

        using var reader = await ExecuteAsync(command, async);

        Assert.True(reader.HasRows);
        Assert.Equal(["id", "name"], [reader.GetName(0), reader.GetName(1)]);
        Assert.Equal([typeof(long), typeof(string)], [reader.GetFieldType(0), reader.GetFieldType(1)]);
        Assert.Throws<InvalidOperationException>(() => reader.GetValue(0));
        Assert.True(await ReadAsync(reader, async));
        Assert.Equal(1L, reader.GetInt64(0));

        Assert.False(_gate.IsSet); // the second row does not exist yet
        _gate.Set();
        Assert.True(await ReadAsync(reader, async));
        Assert.Equal(2L, reader.GetInt64(0));
        Assert.Equal("b", reader.GetString(1));
        Assert.False(await ReadAsync(reader, async));
        Assert.False(await ReadAsync(reader, async));
        Assert.Throws<InvalidOperationException>(() => reader.GetValue(0));
        Assert.False(reader.NextResult());
        Assert.True(reader.HasRows);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task It_sends_one_batch_and_then_closes_the_stream(bool async)
    {
        Serve(Head, Begin, End);
        using var connection = Open();
        using var command = Command(connection, "SELECT @p");
        command.Parameters.Add(new TursoParameter { ParameterName = "@p", Value = 5 });

        using (var reader = await ExecuteAsync(command, async))
        {
            Assert.False(reader.HasRows);
            Assert.False(await ReadAsync(reader, async));
        }

        Assert.Equal(
            ("/v3/cursor", """{"baton":null,"batch":{"steps":[{"stmt":{"sql":"PRAGMA foreign_keys=ON","args":[],"named_args":[],"want_rows":false}},{"condition":{"type":"ok","step":0},"stmt":{"sql":"SELECT @p","args":[],"named_args":[{"name":"p","value":{"type":"integer","value":"5"}}],"want_rows":true}}]}}"""),
            NextRequest());
        Assert.Equal(("/v3/pipeline", """{"baton":"b1","requests":[{"type":"close"}]}"""), NextRequest());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_answer_to_the_statement_before_the_query_is_not_a_result(bool async)
    {
        Serve(
            Head,
            """{"type":"step_begin","step":0,"cols":[{"name":"foreign_keys","decltype":null}]}""",
            """{"type":"row","row":[{"type":"integer","value":"1"}]}""",
            End, Begin, Row(7), End);
        using var connection = Open();
        using var command = Command(connection, "SELECT 1");
        using var reader = await ExecuteAsync(command, async);

        Assert.Equal(2, reader.FieldCount);
        Assert.True(await ReadAsync(reader, async));
        Assert.Equal(7L, reader.GetInt64(0));
        Assert.False(await ReadAsync(reader, async));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task Many_rows_arrive_complete_however_they_are_cut(bool async, bool gzip)
    {
        const int Count = 3000;
        var body = Encoding.UTF8.GetBytes(
            Lines([Head, Begin, .. Enumerable.Range(1, Count).Select(i => Row(i, new string('è', i % 97) + i)), End, """{"type":"replication_index","replication_index":45}"""]));
        _cursor = (response, _) =>
        {
            if (gzip)
            {
                response.AddHeader("Content-Encoding", "gzip");
            }

            using var output = gzip ? new GZipStream(response.OutputStream, CompressionLevel.Fastest) : response.OutputStream;
            for (var at = 0; at < body.Length; at += 7919)
            {
                output.Write(body.AsSpan(at, Math.Min(7919, body.Length - at)));
                output.Flush();
            }
        };
        using var connection = Open();
        using var command = Command(connection);
        using var reader = await ExecuteAsync(command, async);

        var read = 0;
        while (await ReadAsync(reader, async))
        {
            read++;
            Assert.Equal(read, reader.GetInt64(0));
            Assert.Equal(new string('è', read % 97) + read, reader.GetString(1));
        }

        Assert.Equal(Count, read);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task It_works_with_the_HttpClient_of_the_application(bool async)
    {
        Serve(Head, Begin, Row(1), End);
        using var http = new HttpClient();
        using var connection = Open(client: http);
        using var command = Command(connection);
        using var reader = await ExecuteAsync(command, async);

        Assert.True(await ReadAsync(reader, async));
        Assert.False(await ReadAsync(reader, async));
        Assert.Equal("/v3/cursor", NextRequest().Path);
    }

    [Fact]
    public void Another_command_can_run_while_the_rows_are_read()
    {
        _cursor = (_, send) =>
        {
            send(Lines(Head, Begin, Row(1)));
            _gate.Wait(Patience);
            send(Lines(Row(2), End));
        };
        using var connection = Open();
        using var command = Command(connection);
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());

        using var other = Command(connection, "UPDATE t SET name = 'x'");
        other.ExecuteNonQuery();

        _gate.Set();
        Assert.True(reader.Read());
        Assert.False(reader.Read());
    }

    [Fact]
    public void DataTable_Load_does_not_round()
    {
        Serve(Head, Begin, Row(1), """{"type":"row","row":[{"type":"float","value":2.5},{"type":"null"}]}""", End);
        using var connection = Open();
        using var command = Command(connection);
        using var reader = (TursoDataReader)command.ExecuteReader();

        Assert.All(reader.GetColumnSchema(), c => Assert.Equal(typeof(object), c.DataType));
        var table = new DataTable();
        table.Load(reader);

        Assert.Equal([1L, 2.5], table.Rows.Cast<DataRow>().Select(r => r[0]));
    }

    // ---- a result that is not complete never looks complete

    [Theory]
    [InlineData(true, "abort")]
    [InlineData(false, "abort")]
    [InlineData(true, "end")]
    [InlineData(false, "end")]
    [InlineData(true, "half a row")]
    [InlineData(false, "half a row")]
    public async Task An_interrupted_answer_is_an_error(bool async, string how)
    {
        _cursor = (response, send) =>
        {
            send(Lines(Head, Begin, Row(1), Row(2)));
            if (how == "half a row")
            {
                send(Row(3)[..20]);
            }
            else if (how == "abort")
            {
                _gate.Wait(Patience);
                response.Abort();
            }
        };
        using var connection = Open();
        using var command = Command(connection);
        using var reader = await ExecuteAsync(command, async);
        Assert.True(await ReadAsync(reader, async));
        Assert.True(await ReadAsync(reader, async));
        _gate.Set();

        var ex = await Assert.ThrowsAsync<HranaException>(() => ReadAsync(reader, async));

        Assert.Contains("before its end", ex.Message, StringComparison.Ordinal);
        Assert.True(ex.IsTransient);
        Assert.Same(ex, (await Assert.ThrowsAsync<InvalidOperationException>(() => ReadAsync(reader, async))).InnerException);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_error_after_some_rows_is_the_one_of_the_server(bool async)
    {
        Serve(Head, Begin, Row(1), """{"type":"step_error","step":1,"error":{"message":"integer overflow","code":"SQLITE_ERROR"}}""");
        using var connection = Open();
        using var command = Command(connection);
        using var reader = await ExecuteAsync(command, async);
        Assert.True(await ReadAsync(reader, async));

        var ex = await Assert.ThrowsAsync<HranaException>(() => ReadAsync(reader, async));

        Assert.Equal("SQLITE_ERROR", ex.HranaCode);
        Assert.False(ex.IsTransient);
        await Assert.ThrowsAsync<InvalidOperationException>(() => ReadAsync(reader, async));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"type":"row"}""")]
    [InlineData("""{"type":"row","row":[{"type":"integer","value":"x"}]}""")]
    [InlineData(Begin)]
    public void A_malformed_line_is_a_HranaException(string line)
    {
        Serve(Head, Begin, Row(1), line, End);
        using var connection = Open();
        using var command = Command(connection);
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());

        Assert.StartsWith("Malformed Hrana response", Assert.Throws<HranaException>(() => reader.Read()).Message, StringComparison.Ordinal);
    }

    // ---- the query does not start

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_error_before_the_columns_is_thrown_by_ExecuteReader(bool async)
    {
        Serve(Head, """{"type":"step_error","step":1,"error":{"message":"syntax error","code":"SQL_PARSE_ERROR"}}""");
        using var connection = Open();
        using var command = Command(connection);

        Assert.Equal("SQL_PARSE_ERROR", (await Assert.ThrowsAsync<HranaException>(() => ExecuteAsync(command, async))).HranaCode);
    }

    [Theory]
    [InlineData(true, 404)] // a server without cursors
    [InlineData(false, 404)]
    [InlineData(true, 500)] // sqld, for a text it cannot parse
    [InlineData(false, 500)]
    public async Task When_the_server_refuses_the_cursor_the_result_is_read_whole(bool async, int status)
    {
        _cursor = (response, send) =>
        {
            response.StatusCode = status;
            send("no");
        };
        using var connection = Open();
        using var command = Command(connection);
        using var reader = await ExecuteAsync(command, async);

        Assert.True(await ReadAsync(reader, async));
        Assert.Equal("buffered", reader.GetString(0));
        Assert.False(await ReadAsync(reader, async));
        Assert.Equal(["/v3/cursor", "/v3/pipeline"], [NextRequest().Path, NextRequest().Path]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Other_HTTP_errors_are_reported(bool async)
    {
        _cursor = (response, send) =>
        {
            response.StatusCode = 503;
            send("""{"error":"busy"}""");
        };
        using var connection = Open();
        using var command = Command(connection);

        var ex = await Assert.ThrowsAsync<HranaException>(() => ExecuteAsync(command, async));

        Assert.Equal(503, ex.StatusCode);
        Assert.Contains("busy", ex.Message, StringComparison.Ordinal);
    }

    // ---- what is not streamed

    [Theory]
    [InlineData("", "SELECT 1")]
    [InlineData(";Streaming=false", "SELECT 1")]
    [InlineData(";Streaming=true", "INSERT INTO t VALUES (1) RETURNING id")]
    public void These_commands_use_the_pipeline(string option, string sql)
    {
        using var connection = Open(option);
        using var command = Command(connection, sql);
        using var reader = command.ExecuteReader();

        Assert.True(reader.Read());
        Assert.Equal("/v3/pipeline", NextRequest().Path);
    }

    [Fact]
    public void In_a_transaction_nothing_is_streamed()
    {
        using var connection = Open();
        using var transaction = (TursoTransaction)connection.BeginTransaction();
        using var command = Command(connection);
        command.Transaction = transaction;

        Assert.ThrowsAny<Exception>(() => command.ExecuteReader()); // this server knows nothing of transactions

        Assert.Equal("/v3/pipeline", NextRequest().Path);
    }

    // ---- limits, cancellation and early end

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MaxResponseSize_limits_a_row_and_not_the_result(bool async)
    {
        Serve([Head, Begin, .. Enumerable.Range(1, 50).Select(i => Row(i, new string('x', 100))), Row(51, new string('x', 2000)), End]);
        using var connection = Open(";Streaming=true;MaxResponseSize=1000");
        using var command = Command(connection);
        using var reader = await ExecuteAsync(command, async);
        for (var i = 1; i <= 50; i++)
        {
            Assert.True(await ReadAsync(reader, async));
        }

        Assert.Contains("MaxResponseSize", (await Assert.ThrowsAsync<HranaException>(() => ReadAsync(reader, async))).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CommandTimeout_limits_the_wait_for_the_server_and_not_the_time_of_the_application(bool async)
    {
        _cursor = (_, send) =>
        {
            send(Lines(Head, Begin, Row(1)));
            _gate.Wait(Patience);
            send(Lines(Row(2)));
            Thread.Sleep(Patience);
        };
        using var connection = Open();
        using var command = Command(connection, timeout: 1);
        using var reader = await ExecuteAsync(command, async);
        Assert.True(await ReadAsync(reader, async));
        await Task.Delay(1500);
        _gate.Set();
        Assert.True(await ReadAsync(reader, async));

        await Assert.ThrowsAsync<TimeoutException>(() => ReadAsync(reader, async));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ReadAsync(reader, async));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CommandTimeout_applies_before_the_columns_too(bool async)
    {
        _cursor = (_, send) =>
        {
            send(Lines(Head));
            _gate.Wait(Patience);
        };
        using var connection = Open();
        using var command = Command(connection, timeout: 1);

        await Assert.ThrowsAsync<TimeoutException>(() => ExecuteAsync(command, async));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cancel_stops_a_read_that_is_waiting(bool async)
    {
        _cursor = (_, send) =>
        {
            send(Lines(Head, Begin, Row(1)));
            _gate.Wait(Patience);
        };
        using var connection = Open();
        using var command = Command(connection);
        using var reader = await ExecuteAsync(command, async);
        Assert.True(await ReadAsync(reader, async));

        var read = Task.Run(() => ReadAsync(reader, async));
        await Task.Delay(200);
        command.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.WaitAsync(Patience));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ReadAsync(reader, async));
    }

    [Fact]
    public async Task The_token_of_ReadAsync_stops_the_wait()
    {
        _cursor = (_, send) =>
        {
            send(Lines(Head, Begin, Row(1)));
            _gate.Wait(Patience);
        };
        using var connection = Open();
        using var command = Command(connection);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());

        using var cts = new CancellationTokenSource(200);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ReadAsync(cts.Token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_reader_can_be_closed_before_the_last_row(bool async)
    {
        _cursor = (_, send) =>
        {
            send(Lines(Head, Begin, Row(1)));
            _gate.Wait(Patience);
        };
        using var connection = Open();
        using var command = Command(connection);
        var reader = await ExecuteAsync(command, async, CommandBehavior.CloseConnection);
        Assert.True(await ReadAsync(reader, async));

        if (async)
        {
            await reader.DisposeAsync();
        }
        else
        {
            reader.Dispose();
        }

        Assert.Equal(ConnectionState.Closed, connection.State);
        Assert.Throws<InvalidOperationException>(() => reader.Read());
        Assert.Equal("/v3/cursor", NextRequest().Path);
        Assert.Equal("""{"baton":"b1","requests":[{"type":"close"}]}""", NextRequest().Body);
    }

    [Fact]
    public void Closing_the_connection_ends_an_open_reader()
    {
        _cursor = (_, send) =>
        {
            send(Lines(Head, Begin, Row(1), Row(2)));
            _gate.Wait(Patience);
        };
        var connection = Open();
        using var command = Command(connection);
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());

        connection.Close();

        var ex = Assert.Throws<InvalidOperationException>(() => reader.Read());
        Assert.Contains("connection was closed", ex.InnerException!.Message, StringComparison.Ordinal);
    }

    // ---- the option and the queries

    [Theory]
    [InlineData("", false)]
    [InlineData(";Streaming=true", true)]
    [InlineData(";streaming=False", false)]
    public void The_option_is_off_by_default(string option, bool expected)
        => Assert.Equal(expected, new TursoConnectionStringBuilder("Server=https://db.example" + option).Streaming);

    [Fact]
    public void A_wrong_value_of_the_option_fails_when_the_connection_opens()
    {
        using var connection = new TursoConnection("Server=https://db.example;Streaming=1");

        Assert.Contains("Streaming", Assert.Throws<ArgumentException>(connection.Open).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_option_can_be_set_and_removed()
    {
        var builder = new TursoConnectionStringBuilder("Server=https://db.example") { Streaming = true };
        Assert.Contains("Streaming=true", builder.ConnectionString, StringComparison.Ordinal);

        builder.Streaming = false;
        Assert.DoesNotContain("Streaming", builder.ConnectionString, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SELECT 1", true)]
    [InlineData("  \n select 1", true)]
    [InlineData("-- a tag of EF Core; DELETE\n\nSELECT 1", true)]
    [InlineData("/* INSERT */ VALUES (1)", true)]
    [InlineData("WITH a AS (SELECT 1) SELECT * FROM a", true)]
    [InlineData("WITH a AS (SELECT 'delete', \"update\", [insert], @delete, updated_at) SELECT replace (x, 'a', 'b') FROM a", true)]
    [InlineData("WITH a AS (SELECT 1) INSERT INTO t SELECT * FROM a RETURNING id", false)]
    [InlineData("with a as (select 1) replace into t select * from a", false)]
    [InlineData("WITH a AS (SELECT 1) delete FROM t", false)]
    [InlineData("INSERT INTO t SELECT 1", false)]
    [InlineData("PRAGMA table_info('t')", false)]
    [InlineData("EXPLAIN SELECT 1", false)]
    [InlineData("-- SELECT", false)]
    [InlineData("", false)]
    public void Only_queries_are_streamed(string sql, bool expected)
        => Assert.Equal(expected, SqlStatementSplitter.IsQuery(sql));
}
