using System.Data.Common;
using EfTurso.Client;
using Xunit;

namespace EfTurso.TestInfrastructure;

/// <summary>
/// The options of the connection string that every target has (#278). The same checks run on a server and on a file of each
/// engine, with <c>open</c> that adds the options to the connection string of the target.
/// </summary>
internal static class OptionChecks
{
    public static async Task RunAsync(Func<string, TursoConnection> open)
    {
        await GuidsAsync(open);
        await DatesAsync(open);
        await ForeignKeysAsync(open);
        Timeouts(open);
    }

    private static async Task GuidsAsync(Func<string, TursoConnection> open)
    {
        var id = Guid.NewGuid();
        foreach (var (options, type) in new[] { ("", "text"), ("Guid Format=Text", "text"), ("Guid Format=Blob", "blob") })
        {
            await using var connection = open(options);
            await ReadAsync(connection, "SELECT @p, typeof(@p), CASE typeof(@p) WHEN 'blob' THEN hex(@p) ELSE @p END", id, reader =>
            {
                Assert.Equal(id, reader.GetGuid(0));
                Assert.Equal(id, reader.GetFieldValue<Guid?>(0));
                Assert.Equal(type, reader.GetString(1));
                Assert.Equal(type == "blob" ? Convert.ToHexString(id.ToByteArray()) : id.ToString().ToUpperInvariant(), reader.GetString(2));
            });
            await ReadAsync(connection, "SELECT @p", id.ToString(), reader => Assert.Equal(id, reader.GetGuid(0)));

            // Without the option a BLOB is refused: the application would write text next to it.
            await ReadAsync(connection, "SELECT @p", id.ToByteArray(), reader =>
            {
                if (type == "blob")
                {
                    Assert.Equal(id, reader.GetGuid(0));
                }
                else
                {
                    Assert.Contains("Guid Format=Blob", Assert.Throws<FormatException>(() => reader.GetGuid(0)).Message, StringComparison.Ordinal);
                }
            });
        }
    }

    private static async Task DatesAsync(Func<string, TursoConnection> open)
    {
        var utc = new DateTime(2026, 12, 31, 8, 30, 15, 123, DateTimeKind.Utc);
        foreach (var (format, sql) in new[]
        {
            ("Text", "'2026-12-31 08:30:15.123'"),
            ("JulianDay", "julianday('2026-12-31 08:30:15.123')"),
            ("UnixSeconds", "unixepoch('2026-12-31 08:30:15')"),
            ("UnixMilliseconds", "unixepoch('2026-12-31 08:30:15') * 1000 + 123"),
        })
        {
            await using var connection = open($"DateTime Format={format};DateTime Kind=Utc");
            var expected = format == "UnixSeconds" ? utc.AddMilliseconds(-123) : utc;

            // The same instant, whatever the kind of the value, is the value that the database computes.
            foreach (var value in new[] { utc, utc.ToLocalTime(), DateTime.SpecifyKind(utc, DateTimeKind.Unspecified) })
            {
                await ReadAsync(connection, $"SELECT @p, @p = {sql}", value, reader =>
                {
                    Assert.Equal(expected, reader.GetDateTime(0));
                    Assert.Equal(DateTimeKind.Utc, reader.GetDateTime(0).Kind);
                    Assert.Equal(new DateTimeOffset(expected), reader.GetDateTimeOffset(0));
                    if (format != "Text") // a text with a time is not a DateOnly
                    {
                        Assert.Equal(DateOnly.FromDateTime(expected), reader.GetFieldValue<DateOnly>(0));
                    }

                    Assert.True(reader.GetBoolean(1), format);
                });
            }

            await ReadAsync(connection, "SELECT @p", new DateTimeOffset(utc).ToOffset(TimeSpan.FromHours(5)), reader =>
                Assert.Equal(new DateTimeOffset(expected), reader.GetDateTimeOffset(0)));
        }
    }

    private static async Task ForeignKeysAsync(Func<string, TursoConnection> open)
    {
        foreach (var (options, enforced) in new[] { ("", 1L), ("Foreign Keys=True", 1L), ("Foreign Keys=False", 0L) })
        {
            await using var connection = open(options);
            var name = $"Keys_{Guid.NewGuid():N}";
            await using var transaction = await connection.BeginTransactionAsync(); // nothing stays in the database
            await using var command = new TursoCommand(
                $"CREATE TABLE {name} (Id INTEGER PRIMARY KEY, Parent INTEGER REFERENCES {name} (Id))", connection, transaction);
            await command.ExecuteNonQueryAsync();
            command.CommandText = $"INSERT INTO {name} VALUES (1, 99)";
            if (enforced == 1)
            {
                Assert.Equal("SQLITE_CONSTRAINT", (await Assert.ThrowsAnyAsync<TursoException>(() => command.ExecuteNonQueryAsync())).SqliteCode);
            }
            else
            {
                Assert.Equal(1, await command.ExecuteNonQueryAsync());
            }
        }
    }

    private static void Timeouts(Func<string, TursoConnection> open)
    {
        using var connection = open("Default Timeout=7");
        using var command = connection.CreateCommand();
        using DbBatch batch = connection.CreateBatch();
        Assert.Equal(7, command.CommandTimeout);
        Assert.Equal(7, batch.Timeout);
        command.CommandText = "SELECT 1";
        Assert.Equal(1L, command.ExecuteScalar());
    }

    private static async Task ReadAsync(TursoConnection connection, string sql, object value, Action<TursoDataReader> check)
    {
        await using var command = new TursoCommand(sql, connection);
        command.Parameters.AddWithValue("@p", value);
        await using (var reader = await command.ExecuteReaderAsync())
        {
            Assert.True(await reader.ReadAsync());
            check(reader);
        }

        // A batch has a path of its own.
        await using var batch = (TursoBatch)connection.CreateBatch();
        var inBatch = new TursoBatchCommand { CommandText = sql };
        inBatch.Parameters.Add(new TursoParameter("@p", value));
        batch.BatchCommands.Add(inBatch);
        await using var second = (TursoDataReader)await batch.ExecuteReaderAsync();
        Assert.True(await second.ReadAsync());
        check(second);
    }
}
