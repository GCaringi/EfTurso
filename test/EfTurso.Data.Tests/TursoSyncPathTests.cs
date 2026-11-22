using System.Net;
using System.Text;
using Xunit;

namespace EfTurso.Data.Tests;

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

    private string? _lastAuthorization;

    public TursoSyncPathTests()
    {
        var port = FreePort();
        _url = $"http://127.0.0.1:{port}";
        _listener.Prefixes.Add(_url + "/");
        _listener.Start();
        _ = Task.Run(Serve);
    }

    private static int FreePort()
    {
        var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private async Task Serve()
    {
        while (!_stop.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception)
            {
                return;
            }

            _ = Task.Run(() => Answer(context));
        }
    }

    private async Task Answer(HttpListenerContext context)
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
            using (var reader = new StreamReader(context.Request.InputStream))
            {
                await reader.ReadToEndAsync();
            }

            if (_delay > TimeSpan.Zero)
            {
                await Task.Delay(_delay);
            }

            var bytes = Encoding.UTF8.GetBytes(OneResult);
            context.Response.ContentType = "application/json";
            context.Response.ContentLength64 = bytes.Length;
            await context.Response.OutputStream.WriteAsync(bytes);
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

        var results = new long[threads * perThread];
        Parallel.For(0, threads, new ParallelOptions { MaxDegreeOfParallelism = threads }, t =>
        {
            using var connection = Open();
            for (var i = 0; i < perThread; i++)
            {
                results[t * perThread + i] = (long)Scalar(connection)!;
            }
        });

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

        _ = Task.Run(async () =>
        {
            await Task.Delay(300);
            command.Cancel();
        });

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
}
