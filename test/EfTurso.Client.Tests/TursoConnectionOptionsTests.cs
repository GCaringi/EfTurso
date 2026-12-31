using System.Data;
using System.Net;
using System.Text;
using EfTurso.TestInfrastructure;

namespace EfTurso.Client.Tests;

/// <summary>The options of the connection string for the mode, the timeout, the foreign keys and the formats (#278).</summary>
public class TursoConnectionOptionsTests
{
    private const string Server = "Server=https://db.example";

    [Fact]
    public void The_defaults_are_the_behavior_without_options()
    {
        var builder = new TursoConnectionStringBuilder(Server);
        Assert.Equal(TursoOpenMode.ReadWriteCreate, builder.Mode);
        Assert.Null(builder.DefaultTimeout);
        Assert.True(builder.ForeignKeys);
        Assert.Equal(TursoFormats.Default, builder.GetFormats());

        // Setting a default leaves nothing behind.
        builder.Mode = TursoOpenMode.ReadWriteCreate;
        builder.GuidFormat = TursoGuidFormat.Text;
        builder.DateTimeFormat = TursoDateTimeFormat.Text;
        builder.DateTimeKind = DateTimeKind.Unspecified;
        Assert.Equal(Server, builder.ConnectionString);

        // This one says something more than the default: a server is told, whatever its engine (#330).
        builder.ForeignKeys = true;
        Assert.Equal(Server + ";Foreign Keys=true", builder.ConnectionString);
    }

    [Fact]
    public void The_options_survive_a_round_trip()
    {
        var text = new TursoConnectionStringBuilder
        {
            DataSource = "app.db",
            Mode = TursoOpenMode.ReadOnly,
            DefaultTimeout = 5,
            ForeignKeys = false,
            GuidFormat = TursoGuidFormat.Blob,
            DateTimeFormat = TursoDateTimeFormat.UnixSeconds,
            DateTimeKind = DateTimeKind.Utc,
        }.ConnectionString;
        Assert.Equal(
            "Data Source=app.db;Mode=ReadOnly;Default Timeout=5;Foreign Keys=false;Guid Format=Blob;DateTime Format=UnixSeconds;DateTime Kind=Utc", text);

        var read = new TursoConnectionStringBuilder(text);
        Assert.Equal((TursoOpenMode.ReadOnly, 5, false), (read.Mode, read.DefaultTimeout, read.ForeignKeys));
        Assert.Equal(new TursoFormats(TursoGuidFormat.Blob, TursoDateTimeFormat.UnixSeconds, DateTimeKind.Utc), read.GetFormats());
        Assert.Throws<ArgumentOutOfRangeException>(() => read.Mode = (TursoOpenMode)9);
    }

    [Fact]
    public void Case_and_spaces_of_a_key_do_not_matter()
    {
        var builder = new TursoConnectionStringBuilder("server=https://db.example;foreignkeys=FALSE;DEFAULTTIMEOUT=3;guidformat=blob;connect timeout=4");
        Assert.False(builder.ForeignKeys);
        Assert.Equal(3, builder.DefaultTimeout);
        Assert.Equal(TursoGuidFormat.Blob, builder.GuidFormat);
        Assert.Equal(4, builder.ConnectTimeout);
        Assert.True(builder.ContainsKey("Foreign Keys"));
    }

    [Theory]
    [InlineData(Server + ";Mode=ReadOnly", "read-only token")]
    [InlineData(Server + ";Mode=ReadWriteCreate", "read-only token")]
    [InlineData(Server + ";Mode=Memory", "read-only token")]
    [InlineData("Data Source=app.db;Mode=Memory", "does not use a file")]
    [InlineData("Data Source=:memory:;Mode=ReadOnly", "always new")]
    [InlineData("Data Source=:memory:;Mode=ReadWrite", "always new")]
    [InlineData("Data Source=app.db;Mode=1", "'Mode' must be ReadWriteCreate, ReadWrite, ReadOnly or Memory, not '1'")]
    [InlineData("Mode=Wrong", "'Mode' must be")]
    [InlineData(Server + ";Default Timeout=-1", "'Default Timeout' must be")]
    [InlineData(Server + ";Foreign Keys=maybe", "'Foreign Keys' must be true or false")]
    [InlineData(Server + ";Guid Format=Binary", "'Guid Format' must be Text or Blob")]
    [InlineData(Server + ";DateTime Format=Ticks", "'DateTime Format' must be")]
    [InlineData(Server + ";DateTime Kind=2", "'DateTime Kind' must be")]
    public void A_wrong_option_is_refused_when_the_connection_opens(string connectionString, string message)
    {
        using var connection = new TursoConnection(connectionString);
        Assert.Contains(message, Assert.Throws<ArgumentException>(connection.Open).Message, StringComparison.Ordinal);
        Assert.Equal(ConnectionState.Closed, connection.State);

        // What logging and commands read before that does not throw.
        _ = connection.DataSource;
        using var command = connection.CreateCommand();
        Assert.Equal(TursoCommand.DefaultCommandTimeout, command.CommandTimeout);
    }

    [Fact]
    public void The_timeout_of_a_command_goes_before_the_one_of_the_connection_string()
    {
        using var connection = new TursoConnection(Server + ";Default Timeout=0");
        using var command = new TursoCommand();
        Assert.Equal(100, command.CommandTimeout);
        command.Connection = connection;
        Assert.Equal(0, command.CommandTimeout);
        connection.ConnectionString = Server + ";Default Timeout=9";
        Assert.Equal(9, command.CommandTimeout);
        command.CommandTimeout = 100;
        Assert.Equal(100, command.CommandTimeout);
    }

    /// <summary>Keeps what it receives, and does not answer in time if asked to.</summary>
    private sealed class Handler(bool silent) : HttpMessageHandler
    {
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            if (silent)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        }
    }

    [Fact]
    public async Task The_default_timeout_stops_a_command_and_a_batch()
    {
        using var client = new HttpClient(new Handler(silent: true));
        await using var connection = new TursoConnection(Server + ";Default Timeout=1", client);
        await connection.OpenAsync();
        await using var command = new TursoCommand("SELECT 1", connection);
        await using var batch = connection.CreateBatch();
        batch.BatchCommands.Add(new TursoBatchCommand { CommandText = "SELECT 1" });
        await Task.WhenAll(
            Assert.ThrowsAsync<TimeoutException>(() => command.ExecuteScalarAsync()),
            Assert.ThrowsAsync<TimeoutException>(() => batch.ExecuteNonQueryAsync()));
    }

    [Theory]
    [InlineData(";Foreign Keys=True", "PRAGMA foreign_keys=ON")]
    [InlineData(";Foreign Keys=False", "PRAGMA foreign_keys=OFF")]
    [InlineData(";Foreign Keys=False;Streaming=true", "PRAGMA foreign_keys=OFF")]
    public async Task A_request_that_can_write_sets_the_foreign_keys(string options, string pragma)
    {
        using var handler = new Handler(silent: false);
        using var client = new HttpClient(handler);
        await using var connection = new TursoConnection(Server + options, client);
        await connection.OpenAsync();
        await using var command = new TursoCommand("DELETE FROM t RETURNING id", connection);
        await Assert.ThrowsAnyAsync<TursoException>(() => command.ExecuteReaderAsync());
        Assert.Contains(pragma, handler.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void A_local_date_is_written_and_read_with_its_clock()
    {
        var formats = TursoFormats.Default with { Kind = DateTimeKind.Local };
        var local = new DateTime(2026, 7, 1, 10, 0, 0, DateTimeKind.Local);
        foreach (var value in new[] { local, local.ToUniversalTime(), DateTime.SpecifyKind(local, DateTimeKind.Unspecified) })
        {
            Assert.Equal(HranaValue.Text("2026-07-01 10:00:00"), formats.Write(value));
            foreach (var number in new[] { TursoDateTimeFormat.JulianDay, TursoDateTimeFormat.UnixSeconds, TursoDateTimeFormat.UnixMilliseconds })
            {
                Assert.Equal((formats with { DateTime = number }).Write(local), (formats with { DateTime = number }).Write(value));
            }
        }

        foreach (var text in new[] { "2026-07-01 10:00:00", local.ToString("O"), local.ToUniversalTime().ToString("O") })
        {
            var read = formats.ReadDateTime(text);
            Assert.Equal((local, DateTimeKind.Local), (read, read.Kind));
            Assert.Equal(new DateTimeOffset(local), formats.ReadDateTimeOffset(text));
        }

        var seconds = formats with { DateTime = TursoDateTimeFormat.UnixSeconds };
        Assert.Equal((local, DateTimeKind.Local), (seconds.ReadDateTime(new DateTimeOffset(local).ToUnixTimeSeconds()), seconds.ReadDateTime(0L).Kind));
    }

    [Fact]
    public void A_number_can_be_before_1970_and_have_a_fraction()
    {
        var seconds = TursoFormats.Default with { DateTime = TursoDateTimeFormat.UnixSeconds };
        Assert.Equal(new DateTime(1969, 12, 31, 23, 59, 59), seconds.ReadDateTime(-1L));
        Assert.Equal(new DateTime(1970, 1, 1, 0, 0, 1, 500), seconds.ReadDateTime(1.5));
        Assert.Equal(new DateTime(1970, 1, 1), seconds.ReadDateTime("1970-01-01"));
        Assert.Equal(HranaValue.Integer(-1), seconds.Write(new DateTime(1969, 12, 31, 23, 59, 59, 900)));
        Assert.Throws<ArgumentOutOfRangeException>(() => seconds.ReadDateTime(1_800_000_000_000L)); // milliseconds, not seconds

        var julian = TursoFormats.Default with { DateTime = TursoDateTimeFormat.JulianDay };
        foreach (var value in new[] { new DateTime(1600, 2, 29, 23, 59, 59, 999), new DateTime(1970, 1, 1), new DateTime(9999, 12, 31, 23, 59, 59, 999) })
        {
            Assert.Equal(value, julian.ReadDateTime(julian.Write(value).AsFloat));
        }
    }

    [TursoFact]
    public Task A_server_has_the_options_too()
        => OptionChecks.RunAsync(options =>
        {
            var connection = new TursoConnection($"{TursoTestTarget.ClientConnectionString};{options}");
            connection.Open();
            return connection;
        });
}
