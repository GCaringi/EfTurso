using System.Net;
using System.Text;

namespace EfTurso.Client.Tests;

/// <summary>The synchronous path sends real synchronous requests with the client the provider owns (#16).</summary>
public sealed class TursoSyncPathTests : IDisposable
{
    private const string OneResult =
        "{\"baton\":null,\"results\":[{\"type\":\"ok\",\"response\":{\"type\":\"execute\",\"result\":{\"cols\":[{\"name\":\"x\",\"decltype\":null}],\"rows\":[[{\"type\":\"integer\",\"value\":\"1\"}]],\"affected_row_count\":0,\"last_insert_rowid\":null}}},{\"type\":\"ok\",\"response\":{\"type\":\"close\"}}]}";

    private readonly HttpListener _listener = new();
    private readonly string _url;
    private readonly CancellationTokenSource _stop = new();
    private int _requests;
    private int _concurrent;
    private int _maxConcurrent;

    // How long the server takes to answer each request.
    private TimeSpan _delay = TimeSpan.Zero;

    // What the server answers to each request.
    private string _answer = OneResult;

    private string? _lastAuthorization;
    private string? _lastPath;

    public TursoSyncPathTests()
    {
        var port = FreePort();
        _url = $"http://127.0.0.1:{port}";
        _listener.Prefixes.Add(_url + "/");
        _listener.Start();
        new Thread(Serve) { IsBackground = true }.Start();
    }

    private static int FreePort()
    {
        var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    // The server runs on its own threads, never on the thread pool: the tests block many pool threads on purpose
    // (synchronous calls), and a server waiting for a pool thread would starve with them.
    private void Serve()
    {
        while (!_stop.IsCancellationRequested)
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
        var now = Interlocked.Increment(ref _concurrent);
        int seen;
        while (now > (seen = Volatile.Read(ref _maxConcurrent)) && Interlocked.CompareExchange(ref _maxConcurrent, now, seen) != seen)
        {
        }

        try
        {
            Interlocked.Increment(ref _requests);
            _lastAuthorization = context.Request.Headers["Authorization"];
            _lastPath = context.Request.Url?.AbsolutePath;
            string request;
            using (var reader = new StreamReader(context.Request.InputStream))
            {
                request = reader.ReadToEnd();
            }

            if (_delay > TimeSpan.Zero)
            {
                Thread.Sleep(_delay);
            }

            var bytes = Encoding.UTF8.GetBytes(NewStreamHandler.Answer(request, _answer));
            context.Response.ContentType = "application/json";
            context.Response.ContentLength64 = bytes.Length;
            context.Response.OutputStream.Write(bytes);
            context.Response.Close();
        }
        catch (Exception)
        {
            // The client gave up (timeout or cancellation): nothing to answer.
        }
        finally
        {
            Interlocked.Decrement(ref _concurrent);
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Close();
    }

    private TursoConnection Open(string extra = "")
    {
        var connection = new TursoConnection($"Server={_url};Token=secret{extra}");
        connection.Open();
        return connection;
    }

    private static object? Scalar(TursoConnection connection, int? timeout = null)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";
        if (timeout is { } t)
        {
            command.CommandTimeout = t;
        }

        return command.ExecuteScalar();
    }

    [Fact]
    public void A_synchronous_command_runs_against_a_real_server_with_the_token()
    {
        using var connection = Open();

        Assert.Equal(1L, Scalar(connection));

        Assert.Equal(1, _requests);
        Assert.Equal("Bearer secret", _lastAuthorization);
    }

    [Fact]
    public void Many_threads_can_run_synchronous_commands_at_the_same_time()
    {
        _delay = TimeSpan.FromMilliseconds(100);
        const int threads = 16;
        const int perThread = 4;

        // Dedicated threads, not the thread pool (see Serve): this is what a busy synchronous application looks like.
        var results = new long[threads * perThread];
        var failures = new List<Exception>();
        var workers = Enumerable.Range(0, threads).Select(t => new Thread(() =>
        {
            try
            {
                using var connection = Open();
                for (var i = 0; i < perThread; i++)
                {
                    results[t * perThread + i] = (long)Scalar(connection)!;
                }
            }
            catch (Exception ex)
            {
                lock (failures)
                {
                    failures.Add(ex);
                }
            }
        }) { IsBackground = true }).ToList();
        workers.ForEach(w => w.Start());
        Assert.All(workers, w => Assert.True(w.Join(TimeSpan.FromSeconds(60)), "A synchronous command never returned."));

        Assert.Empty(failures);

        Assert.All(results, r => Assert.Equal(1L, r));
        Assert.Equal(threads * perThread, _requests);
        Assert.True(_maxConcurrent > 1, "The requests never overlapped.");
    }

    [Fact]
    public void A_synchronization_context_cannot_deadlock_a_synchronous_command()
    {
        using var connection = Open();
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new SingleThreadContext());
        try
        {
            Assert.Equal(1L, Scalar(connection)); // a context that never runs callbacks would hang an async wait
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    // A context that never runs a posted callback: anything that waits for one deadlocks.
    private sealed class SingleThreadContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
            // Dropped on purpose.
        }
    }

    [Fact]
    public void A_slow_server_ends_with_the_command_timeout()
    {
        _delay = TimeSpan.FromSeconds(5);
        using var connection = Open();
        var started = DateTime.UtcNow;

        var ex = Assert.ThrowsAny<Exception>(() => Scalar(connection, timeout: 1));

        Assert.True(ex is TimeoutException || ex.InnerException is TimeoutException, ex.ToString());
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(4));
    }

    [Fact]
    public void A_synchronous_command_can_be_cancelled()
    {
        _delay = TimeSpan.FromSeconds(5);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";
        var started = DateTime.UtcNow;

        new Thread(() =>
        {
            Thread.Sleep(300);
            command.Cancel();
        }) { IsBackground = true }.Start();

        Assert.ThrowsAny<OperationCanceledException>(() => command.ExecuteScalar());
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(4));
    }

    [Fact]
    public void The_response_size_limit_applies_to_the_synchronous_path()
    {
        using var connection = Open(";MaxResponseSize=50");

        var ex = Assert.Throws<HranaException>(() => Scalar(connection));

        Assert.Contains("MaxResponseSize", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_synchronous_path_follows_the_base_url_of_the_stream()
    {
        // The answers to BEGIN + INSERT + get_autocommit, then to the COMMIT (#144).
        const string exec = "{\"type\":\"ok\",\"response\":{\"type\":\"execute\",\"result\":{\"cols\":[],\"rows\":[],\"affected_row_count\":1,\"last_insert_rowid\":null}}}";
        const string inTransaction = "{\"type\":\"ok\",\"response\":{\"type\":\"get_autocommit\",\"is_autocommit\":false}}";
        _answer = "{\"baton\":\"b1\",\"base_url\":\"" + _url + "/replica\",\"results\":[" + exec + "," + exec + "," + inTransaction + "]}";
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = (TursoTransaction)transaction;
        command.CommandText = "INSERT INTO t VALUES (1)";
        command.ExecuteNonQuery();
        Assert.Equal("/v3/pipeline", _lastPath);

        _answer = "{\"baton\":null,\"results\":[" + exec + "]}";
        transaction.Commit();

        Assert.Equal("/replica/v3/pipeline", _lastPath);
        Assert.Equal("Bearer secret", _lastAuthorization);
    }

    [Fact]
    public void A_stream_closed_inside_a_transaction_is_reported_on_the_synchronous_path()
        => AssertLostTransaction(baton: "null", isAutocommit: "false", "closed the stream"); // #160

    [Fact]
    public void A_transaction_gone_from_a_live_stream_is_reported_on_the_synchronous_path()
        => AssertLostTransaction(baton: "\"b1\"", isAutocommit: "true", "no longer has the transaction open"); // #149

    private void AssertLostTransaction(string baton, string isAutocommit, string message)
    {
        // The answer to BEGIN + INSERT + get_autocommit.
        const string exec = "{\"type\":\"ok\",\"response\":{\"type\":\"execute\",\"result\":{\"cols\":[],\"rows\":[],\"affected_row_count\":1,\"last_insert_rowid\":null}}}";
        var autocommit = "{\"type\":\"ok\",\"response\":{\"type\":\"get_autocommit\",\"is_autocommit\":" + isAutocommit + "}}";
        _answer = "{\"baton\":" + baton + ",\"results\":[" + exec + "," + exec + "," + autocommit + "]}";
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = (TursoTransaction)transaction;
        command.CommandText = "INSERT INTO t VALUES (1)";

        var ex = Assert.Throws<HranaException>(() => command.ExecuteNonQuery());
        Assert.Contains(message, ex.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => command.ExecuteNonQuery());
        Assert.Equal(1, _requests);
    }
}
