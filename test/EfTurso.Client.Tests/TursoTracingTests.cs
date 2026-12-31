using System.Collections.Concurrent;
using System.Data;
using System.Diagnostics;
using System.Net;
using System.Text;

namespace EfTurso.Client.Tests;

/// <summary>
/// The spans of the source <c>EfTurso</c> (#130). The server is a real HTTP one, because the HTTP span of .NET, which
/// must go under ours, exists only with the real handler.
/// </summary>
public sealed class TursoTracingTests : IDisposable
{
    private const string Secret = "s3cr3t";
    private const string Result = """{"cols":[],"rows":[],"affected_row_count":1,"last_insert_rowid":null}""";
    private const string Closed = """{"type":"ok","response":{"type":"close"}}""";
    private const string Executed = """{"type":"ok","response":{"type":"execute","result":""" + Result + "}}";
    private const string Constraint = """{"type":"error","error":{"message":"UNIQUE constraint failed: s3cr3t.id","code":"SQLITE_CONSTRAINT"}}""";
    private const string CursorHead = """{"baton":"b1","base_url":null}""" + "\n" + """{"type":"step_begin","step":1,"cols":[{"name":"id","decltype":"INTEGER"}]}""" + "\n";
    private const string CursorRow = """{"type":"row","row":[{"type":"integer","value":"1"}]}""" + "\n";
    private const string CursorEnd = """{"type":"step_end","affected_row_count":0,"last_insert_rowid":null}""" + "\n";

    private readonly HttpListener _server = new();
    private readonly string _url;
    private readonly ManualResetEventSlim _stall = new();
    private readonly ActivityListener _listener;
    private readonly BlockingCollection<Activity> _stopped = [];
    private readonly Activity _root;
    private Func<string, (int Status, string Body)> _answer = _ => (200, Pipeline(Executed));

    public TursoTracingTests()
    {
        var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        _url = $"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}";
        probe.Stop();
        _server.Prefixes.Add(_url + "/");
        _server.Start();
        new Thread(Serve) { IsBackground = true }.Start();

        // Listeners are global: the trace id tells the spans of this test from the ones of the tests that run in parallel.
        _root = new Activity("test").SetIdFormat(ActivityIdFormat.W3C).Start();
        var trace = _root.TraceId;
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is "EfTurso" or "System.Net.Http",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (activity.TraceId == trace)
                {
                    _stopped.Add(activity);
                }
            },
        };
        ActivitySource.AddActivityListener(_listener);
    }

    public void Dispose()
    {
        _stall.Set();
        _listener.Dispose();
        _root.Stop();
        _server.Close();
    }

    private void Serve()
    {
        while (true)
        {
            HttpListenerContext context;
            try
            {
                context = _server.GetContext();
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
            using var reader = new StreamReader(context.Request.InputStream);
            var request = reader.ReadToEnd();
            var (status, body) = request.Contains("\"requests\":[{\"type\":\"close\"}]", StringComparison.Ordinal)
                ? (200, Pipeline())
                : _answer(context.Request.Url!.AbsolutePath);
            context.Response.StatusCode = status;
            context.Response.OutputStream.Write(Encoding.UTF8.GetBytes(NewStreamHandler.Answer(request, body)));
            context.Response.Close();
        }
        catch (Exception)
        {
            // The client went away.
        }
    }

    private static string Pipeline(params string[] results)
        => "{\"baton\":null,\"results\":[" + string.Join(",", [.. results, Closed]) + "]}";

    private static string Batch(int steps)
        => Pipeline("{\"type\":\"ok\",\"response\":{\"type\":\"batch\",\"result\":{\"step_results\":["
            + string.Join(",", Enumerable.Repeat(Result, steps)) + "],\"step_errors\":[" + string.Join(",", Enumerable.Repeat("null", steps)) + "]}}}");

    private TursoConnection Open(string extra = "", HttpClient? client = null)
    {
        var connection = new TursoConnection($"Server={_url};Token={Secret}{extra}") { HttpClient = client };
        connection.Open();
        return connection;
    }

    private static TursoCommand Command(TursoConnection connection, int timeout = 30)
    {
        var command = new TursoCommand($"SELECT '{Secret}', @p", connection) { CommandTimeout = timeout };
        command.Parameters.Add(new TursoParameter { ParameterName = "@p", Value = Secret });
        return command;
    }

    private static async Task<int> ExecuteAsync(TursoCommand command, bool async)
        => async ? await command.ExecuteNonQueryAsync() : command.ExecuteNonQuery();

    /// <summary>The next span of the provider with this name that has ended.</summary>
    private Activity Next(string name)
    {
        while (_stopped.TryTake(out var activity, TimeSpan.FromSeconds(20)))
        {
            if (activity.Source.Name == "EfTurso" && activity.OperationName == name)
            {
                return activity;
            }
        }

        throw new TimeoutException($"No span '{name}' ended.");
    }

    private static Dictionary<string, object?> Tags(Activity activity) => activity.TagObjects.ToDictionary();

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task A_command_is_one_span_with_the_http_span_under_it(bool async, bool ownClient)
    {
        using var http = ownClient ? new HttpClient() : null;
        using var connection = Open(client: http);
        using var command = Command(connection);

        await ExecuteAsync(command, async);

        Assert.Same(_root, Activity.Current);
        var spans = _stopped.ToList();
        var span = Assert.Single(spans, s => s.Source.Name == "EfTurso");
        Assert.Equal("turso execute", span.OperationName);
        Assert.Equal(ActivityKind.Client, span.Kind);
        Assert.Equal(_root.SpanId, span.ParentSpanId);
        Assert.Equal(ActivityStatusCode.Unset, span.Status);
        Assert.Equal(
            new Dictionary<string, object?> { ["db.system.name"] = "turso", ["turso.request.kind"] = "execute" },
            Tags(span));
        Assert.StartsWith("1", span.Source.Version, StringComparison.Ordinal);
        Assert.DoesNotContain("+", span.Source.Version, StringComparison.Ordinal);
        Assert.Equal(span.SpanId, Assert.Single(spans, s => s.Source.Name == "System.Net.Http").ParentSpanId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_batch_says_how_many_statements_it_has(bool async)
    {
        _answer = _ => (200, Batch(3));
        using var connection = Open();
        using var batch = connection.CreateBatch();
        for (var i = 0; i < 3; i++)
        {
            var command = batch.CreateBatchCommand();
            command.CommandText = "INSERT INTO t VALUES (1)";
            batch.BatchCommands.Add(command);
        }

        _ = async ? await batch.ExecuteNonQueryAsync() : batch.ExecuteNonQuery();

        var tags = Tags(Next("turso batch"));
        Assert.Equal("batch", tags["turso.request.kind"]);
        Assert.Equal(3, tags["db.operation.batch.size"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_error_of_the_server_that_arrives_with_http_200_marks_the_span(bool async)
    {
        _answer = _ => (200, Pipeline(Constraint));
        using var connection = Open();
        using var command = Command(connection);

        await Assert.ThrowsAsync<HranaException>(() => ExecuteAsync(command, async));

        var span = Next("turso execute");
        Assert.Equal(ActivityStatusCode.Error, span.Status);
        Assert.Equal("SQLITE_CONSTRAINT", Tags(span)["db.response.status_code"]);
        Assert.Equal("SQLITE_CONSTRAINT", Tags(span)["error.type"]);
        Assert.Same(_root, Activity.Current);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_http_error_marks_the_span_with_its_status(bool async)
    {
        _answer = _ => (503, Secret);
        using var connection = Open();
        using var command = Command(connection);

        await Assert.ThrowsAsync<HranaException>(() => ExecuteAsync(command, async));

        var span = Next("turso execute");
        Assert.Equal(ActivityStatusCode.Error, span.Status);
        Assert.Equal("503", Tags(span)["error.type"]);
        Assert.False(Tags(span).ContainsKey("db.response.status_code"));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task A_timeout_marks_the_span(bool async, bool streaming)
    {
        _answer = _ =>
        {
            _stall.Wait(TimeSpan.FromSeconds(20));
            return (200, "");
        };
        using var connection = Open(streaming ? ";Streaming=true" : "");
        using var command = Command(connection, timeout: 1);

        await Assert.ThrowsAsync<TimeoutException>(async () =>
        {
            using var reader = async ? await command.ExecuteReaderAsync() : command.ExecuteReader();
        });

        var span = Next(streaming ? "turso cursor" : "turso execute");
        Assert.Equal(ActivityStatusCode.Error, span.Status);
        Assert.Equal(typeof(TimeoutException).FullName, Tags(span)["error.type"]);
        Assert.Same(_root, Activity.Current);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_span_of_a_cursor_ends_with_the_reader(bool async)
    {
        _answer = _ => (200, CursorHead + CursorRow + CursorRow + CursorEnd);
        using var connection = Open(";Streaming=true");
        using var command = Command(connection);

        var reader = async ? await command.ExecuteReaderAsync() : command.ExecuteReader();
        Assert.Same(_root, Activity.Current); // the span is open, but the code of the application is not part of it
        Assert.DoesNotContain(_stopped, s => s.Source.Name == "EfTurso");

        using (var work = new Activity("work of the application").Start())
        {
            Assert.True(reader.Read());
            reader.Dispose();
            Assert.Same(work, Activity.Current);
        }

        var span = Next("turso cursor");
        Assert.Equal(ActivityStatusCode.Unset, span.Status);
        Assert.Equal(_root.SpanId, span.ParentSpanId);
        Next("turso close");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_result_that_is_cut_marks_the_span_of_the_cursor(bool async)
    {
        _answer = _ => (200, CursorHead + CursorRow + CursorRow);
        using var connection = Open(";Streaming=true");
        using var command = Command(connection);
        using var reader = async ? await command.ExecuteReaderAsync() : command.ExecuteReader();
        Assert.True(reader.Read());

        Assert.Throws<HranaException>(() =>
        {
            while (reader.Read())
            {
            }
        });

        var span = Next("turso cursor");
        Assert.Equal(ActivityStatusCode.Error, span.Status);
        Assert.Equal(typeof(HranaException).FullName, Tags(span)["error.type"]);
    }

    [Fact]
    public void Closing_the_connection_ends_the_span_of_an_open_cursor()
    {
        _answer = _ => (200, CursorHead + CursorRow + CursorRow + CursorEnd);
        var connection = Open(";Streaming=true");
        using var command = Command(connection);
        using var reader = command.ExecuteReader();

        connection.Dispose();

        Assert.Equal(ActivityStatusCode.Unset, Next("turso cursor").Status);
        Assert.Same(_root, Activity.Current);
    }

    [Fact]
    public void A_server_without_cursors_gives_a_cursor_span_without_error_and_then_the_ordinary_one()
    {
        _answer = path => path == "/v3/cursor" ? (404, "") : (200, Pipeline(Executed));
        using var connection = Open(";Streaming=true");
        using var command = Command(connection);

        using var reader = command.ExecuteReader();

        Assert.Equal(["turso cursor", "turso execute"], _stopped.Where(s => s.Source.Name == "EfTurso").Select(s => s.OperationName));
        Assert.All(_stopped.Where(s => s.Source.Name == "EfTurso"), s => Assert.Equal(ActivityStatusCode.Unset, s.Status));
    }

    [Fact]
    public void Sql_values_token_and_error_messages_are_never_recorded()
    {
        foreach (var answer in new[] { (200, Pipeline(Executed)), (200, Pipeline(Constraint)), (500, Secret), (200, Secret) })
        {
            _answer = _ => answer;
            using var connection = Open();
            using var command = Command(connection);
            _ = Record.Exception(() => command.ExecuteNonQuery());
        }

        var spans = _stopped.Where(s => s.Source.Name == "EfTurso").ToList();
        Assert.Equal(4, spans.Count);
        Assert.All(spans, span =>
        {
            Assert.DoesNotContain(Secret, span.DisplayName, StringComparison.Ordinal);
            Assert.Null(span.StatusDescription);
            Assert.Empty(span.Events);
            Assert.Empty(span.Baggage);
            Assert.DoesNotContain(span.TagObjects, tag => tag.Value?.ToString()?.Contains(Secret, StringComparison.Ordinal) == true);
        });
    }
}
