using EfTurso.Client;
using EfTurso.Database.Data;
using Microsoft.EntityFrameworkCore;

namespace EfTurso.Database.Tests;

public class TursoDatabaseConnectionTests
{
    [Fact]
    public void The_engine_is_the_version_the_C_interface_was_written_for()
        => Assert.Equal("0.8.3", TursoDatabaseDataSource.EngineVersion);

    [Fact]
    public void A_file_is_created_kept_and_released()
    {
        using var database = new TemporaryDatabase();
        using (var connection = database.Open())
        {
            connection.Run("CREATE TABLE t (v TEXT)");
            connection.Run("INSERT INTO t VALUES (@v)", ("@v", "kept"));
        }

        using (var connection = database.Open())
        {
            Assert.Equal("kept", connection.Scalar("SELECT v FROM t"));
        }

        // Fails on Windows while the engine has the file open.
        using var file = new FileStream(database.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Fact]
    public void ServerVersion_can_be_read_for_the_first_time_inside_a_transaction()
    {
        using var database = new TemporaryDatabase();
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        Assert.StartsWith("3.", connection.ServerVersion, StringComparison.Ordinal);
        transaction.Commit();
    }

    [Fact]
    public void Functions_of_the_application_run_in_SQL()
    {
        using var database = new TemporaryDatabase();
        using var connection = database.Open();
        TestInfrastructure.FunctionChecks.Run(connection, errorEndsTransaction: true);

        // One function for each name, and no collation in the schema.
        connection.CreateFunction("f", (long x) => x);
        connection.CreateFunction("f", (long x, long y) => x + y);
        Assert.Equal(3L, connection.Scalar("SELECT f(1, 2)"));
        Assert.Throws<TursoException>(() => connection.Scalar("SELECT f(1)"));
        connection.CreateCollation("MINE", string.CompareOrdinal);

        // The engine would go on using its own, without an error.
        Assert.Throws<NotSupportedException>(() => connection.CreateFunction("Upper", (string x) => x));
        Assert.Throws<NotSupportedException>(() => connection.CreateAggregate("sum", 0L, (long total, long x) => total + x));
        Assert.Throws<NotSupportedException>(() => connection.CreateCollation("nocase", string.CompareOrdinal));
        Assert.Equal("A", connection.Scalar("SELECT upper('a')"));
        Assert.Contains(
            "custom collations are not supported",
            Assert.Throws<TursoException>(() => connection.Run("CREATE TABLE t (v TEXT COLLATE MINE)")).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Functions_live_as_long_as_their_connection()
    {
        using var database = new TemporaryDatabase();
        TestInfrastructure.FunctionChecks.Memory(database.Open);
    }

    [Fact]
    public async Task GetSchema_describes_the_tables_of_a_file()
    {
        using var database = new TemporaryDatabase();
        await using var connection = database.Open();
        await TestInfrastructure.SchemaChecks.RunAsync(connection, limited: true);
    }

    private static TursoConnection OpenWith(string connectionString)
    {
        var connection = new TursoDatabaseDataSource(connectionString).CreateConnection();
        connection.Open();
        return connection;
    }

    [Fact]
    public async Task The_options_of_the_connection_string_apply_to_a_file()
    {
        using var database = new TemporaryDatabase();
        await TestInfrastructure.OptionChecks.RunAsync(options => OpenWith($"{database.ConnectionString};{options}"));

        using var memory = OpenWith("Mode=Memory");
        Assert.Equal(":memory:", memory.DataSource);
        Assert.Equal(1L, memory.Scalar("SELECT 1"));
    }

    [Fact]
    public void The_mode_decides_whether_a_file_is_created_and_written()
    {
        using var database = new TemporaryDatabase();
        foreach (var mode in new[] { "ReadOnly", "ReadWrite" })
        {
            Assert.Equal("SQLITE_CANTOPEN", Assert.Throws<TursoException>(() => OpenWith($"{database.ConnectionString};Mode={mode}")).SqliteCode);
            Assert.False(File.Exists(database.FilePath));
        }

        using var write = OpenWith($"{database.ConnectionString};Mode=ReadWriteCreate");
        write.Run("CREATE TABLE t (v)");
        using var read = OpenWith($"{database.ConnectionString};Mode=ReadOnly");
        foreach (var sql in new[] { "INSERT INTO t VALUES (2)", "CREATE TABLE u (v)", "DROP TABLE t" })
        {
            Assert.Contains("query_only", Assert.Throws<TursoException>(() => read.Run(sql)).Message, StringComparison.Ordinal);
        }

        // The connections of the process share the file, and the others still write.
        using var other = OpenWith($"{database.ConnectionString};Mode=ReadWrite");
        Assert.Equal(1, other.Run("INSERT INTO t VALUES (1)"));
        Assert.Equal(1L, read.Scalar("SELECT COUNT(*) FROM t"));
    }

    [Fact]
    public void Values_come_back_as_they_were()
    {
        using var database = new TemporaryDatabase();
        using var connection = database.Open();
        foreach (var value in new object[]
        {
            long.MinValue, long.MaxValue, 0L, 1.0, -1.5e300, "", "caffè 🚀", "a\0b", Array.Empty<byte>(), new byte[] { 0, 255, 0 }, DBNull.Value,
        })
        {
            Assert.Equal(value, connection.Scalar("SELECT @v", ("@v", value)));
        }
    }

    [Theory]
    [InlineData("@v")]
    [InlineData(":v")]
    [InlineData("$v")]
    public void A_parameter_is_found_by_name_wherever_it_is_used(string marker)
    {
        using var database = new TemporaryDatabase();
        using var connection = database.Open();
        Assert.Equal("ab-ab", connection.Scalar($"SELECT {marker} || '-' || {marker}", ("w", "unused"), ("v", "ab")));
    }

    [Fact]
    public void Foreign_keys_are_enforced_on_every_connection()
    {
        using var database = new TemporaryDatabase();
        using var first = database.Open();
        first.Run("CREATE TABLE p (id INTEGER PRIMARY KEY); CREATE TABLE c (pid INTEGER REFERENCES p (id) ON DELETE CASCADE);");
        using var second = database.Open();
        foreach (var connection in new[] { first, second })
        {
            var error = Assert.Throws<TursoException>(() => connection.Run("INSERT INTO c VALUES (99)"));
            Assert.Equal("SQLITE_CONSTRAINT", error.SqliteCode);
            Assert.False(error.IsTransient);
        }

        second.Run("INSERT INTO p VALUES (1); INSERT INTO c VALUES (1); DELETE FROM p;");
        Assert.Equal(0L, first.Scalar("SELECT COUNT(*) FROM c"));
    }

    // The engine alone runs the first statement and ignores the others.
    [Fact]
    public void The_second_statement_is_never_ignored()
    {
        using var database = new TemporaryDatabase();
        using var connection = database.Open();
        Assert.Equal(-1, connection.Run("CREATE TABLE t (v); -- comment; \n INSERT INTO t VALUES (';'); INSERT INTO t VALUES (2)"));
        Assert.Equal(2L, connection.Scalar("SELECT COUNT(*) FROM t; -- the end"));
        Assert.Equal("SQL_MANY_STATEMENTS", Assert.Throws<TursoException>(() => connection.Scalar("SELECT 1; SELECT 2")).SqliteCode);
        Assert.Throws<TursoException>(() => connection.Scalar("SELECT 1 \0 garbage"));
    }

    [Fact]
    public void Each_memory_database_is_separate_and_ends_with_its_connection()
    {
        using var source = new TursoDatabaseDataSource("Data Source=:memory:");
        using var first = (TursoConnection)source.OpenConnection();
        using var second = (TursoConnection)source.OpenConnection();
        first.Run("CREATE TABLE t (v)");
        Assert.Equal(1L, first.Scalar("SELECT COUNT(*) FROM sqlite_master WHERE name = 't'"));
        Assert.Equal(0L, second.Scalar("SELECT COUNT(*) FROM sqlite_master WHERE name = 't'"));
    }

    [Fact]
    public void An_open_transaction_is_rolled_back_when_the_connection_closes()
    {
        using var database = new TemporaryDatabase();
        using var observer = database.Open();
        observer.Run("CREATE TABLE t (v)");
        var connection = database.Open();
        connection.BeginTransaction();
        connection.Run("INSERT INTO t VALUES (1)");
        connection.Close();

        Assert.Equal(0L, observer.Scalar("SELECT COUNT(*) FROM t"));
        observer.Run("INSERT INTO t VALUES (2)"); // the lock is free
    }

    [Fact]
    public void A_stale_transaction_fails_as_transient_and_saves_nothing()
    {
        using var database = new TemporaryDatabase();
        using var first = database.Open();
        using var second = database.Open();
        first.Run("CREATE TABLE t (v)");
        using (first.BeginTransaction())
        {
            Assert.Equal(0L, first.Scalar("SELECT COUNT(*) FROM t"));
            second.Run("INSERT INTO t VALUES ('other')");
            var error = Assert.Throws<TursoException>(() => first.Run("INSERT INTO t VALUES ('stale')"));
            Assert.Equal("SQLITE_BUSY", error.SqliteCode);
            Assert.True(error.IsTransient);
        }

        Assert.Equal("other", first.Scalar("SELECT group_concat(v) FROM t"));
    }

    [Fact]
    public async Task Threads_with_a_connection_each_write_to_the_same_file()
    {
        using var database = new TemporaryDatabase();
        using (var connection = database.Open())
        {
            connection.Run("CREATE TABLE t (id INTEGER PRIMARY KEY AUTOINCREMENT, w INTEGER)");
        }

        await Task.WhenAll(Enumerable.Range(0, 4).Select(writer => Task.Run(() =>
        {
            for (var i = 0; i < 25; i++)
            {
                using var connection = database.Open();
                connection.Run("INSERT INTO t (w) VALUES (@w)", ("@w", writer));
            }
        })));

        using var reader = database.Open();
        Assert.Equal(100L, reader.Scalar("SELECT COUNT(*) FROM t"));
        Assert.Equal("ok", reader.Scalar("PRAGMA integrity_check"));
    }

    [Fact]
    public async Task A_long_query_stops_at_its_timeout_and_when_it_is_cancelled()
    {
        const string Endless = "WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n) SELECT i FROM n";
        using var database = new TemporaryDatabase();
        using var connection = database.Open();

        using var command = new TursoCommand(Endless, connection) { CommandTimeout = 1 };
        Assert.Throws<TimeoutException>(() => command.ExecuteNonQuery());

        command.CommandTimeout = 0;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.Run(() => command.ExecuteNonQueryAsync(cancellation.Token)));
        Assert.Equal(1L, connection.Scalar("SELECT 1"));
    }

    // turso_version() is a function of this engine only.
    [Fact]
    public async Task Both_engines_work_in_the_same_application()
    {
        using var sqlite = new TemporaryDatabase();
        using var turso = new TemporaryDatabase();
        await using var sqliteContext = new DbContext(new DbContextOptionsBuilder().UseTurso(sqlite.ConnectionString).Options);
        await using var tursoContext = new DbContext(new DbContextOptionsBuilder().UseTursoDatabase(turso.ConnectionString).Options);
        const string Version = "SELECT turso_version() AS Value";
        for (var i = 0; i < 2; i++)
        {
            Assert.NotEmpty(await tursoContext.Database.SqlQueryRaw<string>(Version).ToListAsync());
            await Assert.ThrowsAsync<TursoException>(() => sqliteContext.Database.SqlQueryRaw<string>(Version).ToListAsync());
        }

        // The type of the connections is the same, but one that was created for an engine is refused by the other provider.
        using var other = new EfTurso.Data.TursoSqliteDataSource(sqlite.ConnectionString).CreateConnection();
        Assert.Throws<NotSupportedException>(() => new DbContextOptionsBuilder().UseTursoDatabase(other));
        using var own = new TursoDatabaseDataSource(turso.ConnectionString).CreateConnection();
        Assert.Throws<NotSupportedException>(() => new DbContextOptionsBuilder().UseTurso(own));

        // One without an engine gets that of the provider.
        using var plain = new TursoConnection(turso.ConnectionString);
        await using var plainContext = new DbContext(new DbContextOptionsBuilder().UseTursoDatabase(plain).Options);
        Assert.NotEmpty(await plainContext.Database.SqlQueryRaw<string>(Version).ToListAsync());
        Assert.Throws<NotSupportedException>(() => new DbContextOptionsBuilder().UseTurso(plain));
        await using var transaction = await tursoContext.Database.BeginImmediateTransactionAsync();
    }

    // A typing mistake in the scheme must not become the name of a file.
    [Theory]
    [InlineData("htps://db.turso.io")]
    [InlineData("file://app.db")]
    [InlineData("http://db.turso.io")]
    public void A_wrong_URL_is_refused(string server)
        => Assert.ThrowsAny<ArgumentException>(() => new TursoDatabaseDataSource($"Server={server}").OpenConnection());

    [Theory]
    [InlineData("turso://db-org.turso.io")]
    [InlineData("libsql://db-org.turso.io")]
    [InlineData("https://db-org.turso.io")]
    public void A_URL_is_a_remote_database(string server)
    {
        using var connection = new TursoDatabaseDataSource($"Server={server};Token=secret").CreateConnection();
        connection.Open(); // sends nothing
        Assert.Null(connection.LocalPath);
        Assert.Equal("db-org.turso.io", connection.DataSource);
        Assert.DoesNotContain("secret", new TursoDatabaseDataSource($"Server={server};Token=secret").ConnectionString, StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_that_is_not_a_database_is_reported_and_released()
    {
        using var database = new TemporaryDatabase();
        File.WriteAllText(database.FilePath, new string('x', 8192));
        Assert.Throws<TursoException>(() =>
        {
            using var connection = database.Open();
            connection.Scalar("SELECT COUNT(*) FROM sqlite_master");
        });
    }
}
