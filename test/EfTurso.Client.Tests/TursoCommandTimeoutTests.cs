using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace EfTurso.Client.Tests;

/// <summary>
/// <c>CommandTimeout</c> and <c>Cancel()</c> (#18): a timeout is a <see cref="TimeoutException" /> (transient),
/// a cancellation is an <see cref="OperationCanceledException" /> (never retried: the detector has its own tests).
/// </summary>
public class TursoCommandTimeoutTests
{
    private const string Ok = """{"baton":null,"results":[{"type":"ok","response":{"type":"execute","result":{"cols":[],"rows":[],"affected_row_count":0,"last_insert_rowid":null}}}]}""";

    /// <summary>Answers after <c>delay</c>, or never (until cancelled) when it is null.</summary>
    private sealed class SlowHandler(TimeSpan? delay) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(delay ?? Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Ok, Encoding.UTF8, "application/json") };
        }
    }

    private static HranaHttpClient Client(TimeSpan? responseDelay)
        => new(new HttpClient(new NewStreamHandler(new SlowHandler(responseDelay))) { BaseAddress = new Uri("https://db.example") });

    /// <summary>A loopback server that accepts connections and never answers.</summary>
    private sealed class SilentServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly List<TcpClient> _clients = [];
        private readonly TaskCompletionSource _connected = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public SilentServer()
        {
            _listener.Start();
            _ = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        _clients.Add(await _listener.AcceptTcpClientAsync());
                        _connected.TrySetResult();
                    }
                }
                catch (Exception)
                {
                    // stopped
                }
            });
        }

        /// <summary>Completes when a command has reached the server, so it is running and can be cancelled.</summary>
        public Task Connected => _connected.Task.WaitAsync(TimeSpan.FromSeconds(60));

        // A distinct port per server: the HTTP client is cached per URL.
        public string ConnectionString => $"Server=http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";

        public void Dispose()
        {
            _listener.Stop();
            foreach (var client in _clients)
            {
                client.Dispose();
            }
        }
    }

    // ---- client

    [Fact]
    public async Task A_request_that_outlasts_the_timeout_throws_TimeoutException()
    {
        using var client = Client(responseDelay: null);

        var watch = Stopwatch.StartNew();
        var ex = await Assert.ThrowsAsync<TimeoutException>(
            () => client.ExecuteStmtAsync("SELECT 1", timeout: TimeSpan.FromMilliseconds(200)));

        Assert.IsAssignableFrom<OperationCanceledException>(ex.InnerException);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"took {watch.Elapsed}");
    }

    [Fact]
    public async Task A_cancelled_token_throws_OperationCanceledException_not_TimeoutException()
    {
        using var client = Client(responseDelay: null);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        var ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.ExecuteStmtAsync("SELECT 1", timeout: TimeSpan.FromMinutes(5), cancellationToken: cts.Token));

        Assert.IsNotType<TimeoutException>(ex);
    }

    [Fact]
    public async Task A_request_within_the_timeout_succeeds_and_no_timeout_means_no_limit()
    {
        using var client = Client(responseDelay: TimeSpan.FromMilliseconds(100));

        await client.ExecuteStmtAsync("SELECT 1", timeout: TimeSpan.FromSeconds(30));
        await client.ExecuteStmtAsync("SELECT 1", timeout: Timeout.InfiniteTimeSpan);
    }

    [Fact]
    public async Task The_batch_honours_the_timeout_too()
    {
        using var client = Client(responseDelay: null);

        await Assert.ThrowsAsync<TimeoutException>(
            () => client.ExecuteBatchAsync([new HranaBatchStatement("SELECT 1")], TimeSpan.FromMilliseconds(200)));
    }

    [Fact]
    public async Task A_negative_timeout_is_rejected()
    {
        using var client = Client(responseDelay: TimeSpan.Zero);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => client.ExecuteStmtAsync("SELECT 1", timeout: TimeSpan.FromSeconds(-1)));
    }

    // ---- command

    [Fact]
    public void CommandTimeout_defaults_to_100_seconds_and_rejects_negative_values()
    {
        var command = new TursoCommand();

        Assert.Equal(TursoCommand.DefaultCommandTimeout, command.CommandTimeout);
        Assert.Equal(100, command.CommandTimeout);

        command.CommandTimeout = 0;
        Assert.Equal(0, command.CommandTimeout);
        Assert.Throws<ArgumentOutOfRangeException>(() => command.CommandTimeout = -1);
        Assert.Equal(0, command.CommandTimeout);
    }

    [Fact]
    public void The_command_gives_up_after_CommandTimeout_with_a_TimeoutException()
    {
        using var server = new SilentServer();
        using var connection = new TursoConnection(server.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";
        command.CommandTimeout = 1;

        var watch = Stopwatch.StartNew();
        Assert.Throws<TimeoutException>(() => command.ExecuteScalar());
        Assert.InRange(watch.Elapsed, TimeSpan.FromMilliseconds(800), TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task The_async_command_gives_up_after_CommandTimeout_with_a_TimeoutException()
    {
        using var server = new SilentServer();
        using var connection = new TursoConnection(server.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";
        command.CommandTimeout = 1;

        await Assert.ThrowsAsync<TimeoutException>(() => command.ExecuteScalarAsync());
    }

    [Fact]
    public async Task Cancel_stops_a_running_async_command_with_OperationCanceledException()
    {
        using var server = new SilentServer();
        using var connection = new TursoConnection(server.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";
        command.CommandTimeout = 60; // if Cancel() does not end it the test fails, instead of waiting forever

        var running = command.ExecuteScalarAsync();
        await server.Connected;
        command.Cancel();

        var ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        Assert.IsNotType<TimeoutException>(ex);
    }

    [Fact]
    public async Task Cancel_stops_a_running_synchronous_command()
    {
        using var server = new SilentServer();
        using var connection = new TursoConnection(server.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";
        command.CommandTimeout = 60; // as above

        // Not a fixed delay: on a busy thread pool the command can start later than that, and Cancel() on a
        // command that has not started does nothing.
        var running = Task.Run(() => command.ExecuteScalar());
        await server.Connected;
        command.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
    }

    [Fact]
    public void Cancel_on_an_idle_command_does_nothing()
    {
        var command = new TursoCommand();

        command.Cancel();
        command.Cancel();
    }
}
