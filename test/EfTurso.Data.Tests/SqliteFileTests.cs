using System.Data.Common;
using System.Diagnostics;
using EfTurso.Client;


namespace EfTurso.Data.Tests;

/// <summary>Connections to a SQLite file, without a server.</summary>
public sealed class SqliteFileTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("efturso-sqlite-").FullName;

    private string FilePath => Path.Combine(_folder, "app.db");

    // Fails on Windows if a connection still has the file open.
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private TursoConnection Open(string? path = null)
    {
        var connection = new TursoSqliteDataSource($"Data Source={path ?? FilePath}").CreateConnection();
        connection.Open();
        return connection;
    }

    private static TursoCommand Command(TursoConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        var command = new TursoCommand(sql, connection) { Transaction = connection.CurrentTransaction };
        foreach (var (name, value) in parameters)
        {
            command.Parameters.Add(new TursoParameter { ParameterName = name, Value = value });
        }

        return command;
    }

    private static int Run(TursoConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(connection, sql, parameters);
        return command.ExecuteNonQuery();
    }

    private static object? Scalar(TursoConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(connection, sql, parameters);
        return command.ExecuteScalar();
    }

    [Fact]
    public async Task GetSchema_describes_the_tables_of_a_file()
    {
        await using var connection = Open();
        await TestInfrastructure.SchemaChecks.RunAsync(connection);

        // A virtual table has columns for its own use: here one named like the table, and "rank".
        Run(connection, "CREATE VIRTUAL TABLE Texts USING fts5(Body)");
        Assert.Equal("Body", Assert.Single(connection.GetSchema("Columns", ["Texts"]).Rows.Cast<System.Data.DataRow>())["COLUMN_NAME"]);
    }

    private static TursoConnection OpenWith(string connectionString)
    {
        var connection = new TursoSqliteDataSource(connectionString).CreateConnection();
        connection.Open();
        return connection;
    }

    [Fact]
    public async Task The_options_of_the_connection_string_apply_to_a_file()
    {
        await TestInfrastructure.OptionChecks.RunAsync(options => OpenWith($"Data Source={FilePath};{options}"));

        using var memory = OpenWith("Mode=Memory");
        Assert.Equal(":memory:", memory.DataSource);
        Assert.Equal(1L, Scalar(memory, "SELECT 1"));
    }

    [Fact]
    public void The_mode_decides_whether_a_file_is_created_and_written()
    {
        foreach (var mode in new[] { "ReadOnly", "ReadWrite" })
        {
            Assert.Equal("SQLITE_CANTOPEN", Assert.Throws<TursoException>(() => OpenWith($"Data Source={FilePath};Mode={mode}")).SqliteCode);
            Assert.False(File.Exists(FilePath));
        }

        using (var create = OpenWith($"Data Source={FilePath};Mode=ReadWriteCreate"))
        {
            Run(create, "CREATE TABLE t (v)");
        }

        using (var write = OpenWith($"Data Source={FilePath};Mode=ReadWrite"))
        {
            Assert.Equal(1, Run(write, "INSERT INTO t VALUES (1)"));
        }

        using var read = OpenWith($"Data Source={FilePath};Mode=ReadOnly");
        Assert.Equal(1L, Scalar(read, "SELECT COUNT(*) FROM t"));
        Assert.Equal("SQLITE_READONLY", Assert.Throws<TursoException>(() => Run(read, "INSERT INTO t VALUES (2)")).SqliteCode);
        Assert.Equal("SQLITE_READONLY", Assert.Throws<TursoException>(() => Run(read, "CREATE TABLE u (v)")).SqliteCode);
    }

    [Fact]
    public void The_default_timeout_stops_a_query()
    {
        using var connection = OpenWith("Mode=Memory;Default Timeout=1");
        Assert.Throws<TimeoutException>(
            () => Scalar(connection, "WITH RECURSIVE n (i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n) SELECT COUNT(*) FROM n"));
    }

    [Fact]
    public void A_file_is_created_and_kept()
    {
        using (var connection = Open())
        {
            Assert.Equal(FilePath, connection.DataSource);
            Assert.StartsWith("3.", connection.ServerVersion, StringComparison.Ordinal);
            Assert.Equal(0, Run(connection, "CREATE TABLE t (v TEXT)"));
            Assert.Equal(2, Run(connection, "INSERT INTO t VALUES (@v), ('b')", ("@v", "a")));
            Assert.Equal(0, Run(connection, "CREATE TABLE u (v TEXT)")); // not the 2 rows of the statement before
            Assert.Equal(0, Run(connection, "DELETE FROM t WHERE v = 'none'"));
        }

        using var again = Open();
        Assert.Equal("a,b", Scalar(again, "SELECT group_concat(v) FROM t"));
    }

    [Fact]
    public void ServerVersion_can_be_read_for_the_first_time_inside_a_transaction()
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        Assert.StartsWith("3.", connection.ServerVersion, StringComparison.Ordinal);
        transaction.Commit();
    }

    [Fact]
    public void Functions_of_the_application_run_in_SQL()
    {
        using var connection = Open();
        TestInfrastructure.FunctionChecks.Run(connection);

        // One name can have a function for each number of arguments, and none of them touches REGEXP.
        connection.CreateFunction("f", (long x) => x);
        connection.CreateFunction("f", (long x, long y) => x + y);
        Assert.Equal("1,3", Scalar(connection, "SELECT f(1) || ',' || f(1, 2)"));
        Assert.Equal(1L, Scalar(connection, "SELECT 'abc' REGEXP '^a'"));

        // A function of SQLite can be replaced.
        connection.CreateFunction("upper", (string x) => "my " + x);
        Assert.Equal("my a", Scalar(connection, "SELECT upper('a')"));
    }

    [Fact]
    public void Functions_live_as_long_as_their_connection()
        => TestInfrastructure.FunctionChecks.Memory(() => Open());

    [Fact]
    public void An_index_uses_a_function_and_a_collation_of_the_application()
    {
        using var connection = Open();
        var fail = false;
        connection.CreateFunction("size", (string x) => x.Length, isDeterministic: true);
        connection.CreateCollation("LENGTH", (x, y) => fail ? throw new InvalidDataException("not now") : x.Length.CompareTo(y.Length));
        Run(connection, "CREATE TABLE t (v TEXT COLLATE LENGTH UNIQUE)");
        Run(connection, "CREATE INDEX i ON t (size(v))");
        Run(connection, "INSERT INTO t VALUES ('ccc'), ('a')");
        Assert.Equal("SQLITE_CONSTRAINT", Assert.Throws<TursoException>(() => Run(connection, "INSERT INTO t VALUES ('b')")).SqliteCode);
        Assert.Equal("a,ccc", Scalar(connection, "SELECT group_concat(v) FROM (SELECT v FROM t ORDER BY v)"));
        Assert.Equal("ccc", Scalar(connection, "SELECT v FROM t WHERE size(v) = 3"));

        // SQLite would save a row in the wrong place of the index.
        fail = true;
        Assert.IsType<InvalidDataException>(Assert.Throws<TursoException>(() => Run(connection, "INSERT INTO t VALUES ('bb')")).InnerException);
        using (var transaction = connection.BeginTransaction())
        {
            Assert.IsType<InvalidDataException>(Assert.Throws<TursoException>(() => Run(connection, "INSERT INTO t VALUES ('bb')")).InnerException);
            Assert.ThrowsAny<Exception>(transaction.Commit);
        }

        fail = false;
        Assert.Equal(2L, Scalar(connection, "SELECT COUNT(*) FROM t"));
        Assert.Equal("ok", Scalar(connection, "PRAGMA integrity_check"));
        Assert.Equal(1, Run(connection, "INSERT INTO t VALUES ('bb')"));
    }

    [Fact]
    public void A_timeout_stops_a_query_that_calls_a_function()
    {
        using var connection = OpenWith("Mode=Memory;Default Timeout=1");
        connection.CreateFunction("same", (long x) => x);
        connection.CreateCollation("ANY", string.CompareOrdinal);
        Assert.Throws<TimeoutException>(
            () => Scalar(connection, "WITH RECURSIVE n (i) AS (SELECT 1 UNION ALL SELECT same(i) FROM n) SELECT COUNT(*) FROM n"));
        Assert.Equal(1L, Scalar(connection, "SELECT same(1)"));
    }

    [Fact]
    public void The_formats_of_the_connection_string_apply_to_a_function()
    {
        using var connection = OpenWith("Mode=Memory;Guid Format=Blob");
        var id = Guid.NewGuid();
        connection.CreateFunction("same", (Guid x) => x == id ? x : Guid.Empty);
        Assert.Equal(id.ToByteArray(), Scalar(connection, "SELECT same(@v)", ("@v", id)));
    }

    [Fact]
    public void Only_a_new_file_gets_the_WAL_mode()
    {
        using (var connection = Open())
        {
            Assert.Equal("wal", Scalar(connection, "PRAGMA journal_mode"));
            Assert.Equal("delete", Scalar(connection, "PRAGMA journal_mode = 'delete'"));
            Run(connection, "CREATE TABLE t (v)");
        }

        using var again = Open();
        Assert.Equal("delete", Scalar(again, "PRAGMA journal_mode"));
    }

    [Fact]
    public void Values_come_back_as_they_were()
    {
        using var connection = Open(":memory:");
        foreach (var value in new object[]
        {
            long.MinValue, long.MaxValue, 0L, 1.0, -1.5e300, "", "caffè 🚀", "a\0b", Array.Empty<byte>(), new byte[] { 0, 255, 0 }, DBNull.Value,
        })
        {
            Assert.Equal(value, Scalar(connection, "SELECT @v", ("@v", value)));
        }
    }

    [Fact]
    public void Constraints_and_foreign_keys_are_enforced_with_the_codes_of_SQLite()
    {
        using var connection = Open();
        Run(connection, "CREATE TABLE p (id INTEGER PRIMARY KEY, u TEXT UNIQUE); CREATE TABLE c (pid INTEGER NOT NULL REFERENCES p (id)); INSERT INTO p VALUES (1, 'x');");
        foreach (var (sql, code) in new[]
        {
            ("INSERT INTO c VALUES (99)", "SQLITE_CONSTRAINT"),
            ("INSERT INTO c VALUES (NULL)", "SQLITE_CONSTRAINT"),
            ("INSERT INTO p VALUES (1, 'y')", "SQLITE_CONSTRAINT"),
            ("INSERT INTO p VALUES (2, 'x')", "SQLITE_CONSTRAINT"),
            ("SELECT * FROM missing", "SQLITE_ERROR"),
        })
        {
            var error = Assert.Throws<TursoException>(() => Run(connection, sql));
            Assert.Equal(code, error.SqliteCode);
            Assert.False(error.IsTransient);
        }
    }

    [Fact]
    public void The_second_statement_is_never_ignored()
    {
        using var connection = Open();
        Assert.Equal(-1, Run(connection, "; CREATE TABLE t (v); -- comment; \n ;; INSERT INTO t VALUES (';'); INSERT INTO t VALUES (2)"));
        Assert.Equal(2L, Scalar(connection, "SELECT COUNT(*) FROM t; -- the end"));
        Assert.Equal("SQL_MANY_STATEMENTS", Assert.Throws<TursoException>(() => Scalar(connection, "SELECT 1;; SELECT 2")).SqliteCode);
        Assert.Throws<TursoException>(() => Scalar(connection, "SELECT 1 \0 garbage"));
    }

    [Fact]
    public void An_open_transaction_is_rolled_back_when_the_connection_closes()
    {
        using var observer = Open();
        Run(observer, "CREATE TABLE t (v)");
        var connection = Open();
        connection.BeginTransaction();
        Run(connection, "INSERT INTO t VALUES (1)");
        connection.Close();

        Assert.Equal(0L, Scalar(observer, "SELECT COUNT(*) FROM t"));
        Run(observer, "INSERT INTO t VALUES (2)"); // the lock is free
    }

    [Fact]
    public void A_stale_transaction_fails_as_transient_and_saves_nothing()
    {
        using var first = Open();
        using var second = Open();
        Run(first, "CREATE TABLE t (v)");
        using (first.BeginTransaction())
        {
            Assert.Equal(0L, Scalar(first, "SELECT COUNT(*) FROM t"));
            Run(second, "INSERT INTO t VALUES ('other')");
            var error = Assert.Throws<TursoException>(() => Run(first, "INSERT INTO t VALUES ('stale')"));
            Assert.Equal("SQLITE_BUSY", error.SqliteCode);
            Assert.True(error.IsTransient);
        }

        Assert.Equal("other", Scalar(first, "SELECT group_concat(v) FROM t"));
    }

    [Fact]
    public async Task A_long_query_stops_at_its_timeout_and_when_it_is_cancelled()
    {
        // It returns no row, so only SQLite can stop it.
        const string Endless = "WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n) SELECT COUNT(*) FROM n";
        using var connection = Open();
        using var command = new TursoCommand(Endless, connection) { CommandTimeout = 1 };
        Assert.Throws<TimeoutException>(() => command.ExecuteNonQuery());

        command.CommandTimeout = 0;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.Run(() => command.ExecuteNonQueryAsync(cancellation.Token)));
        Assert.Equal(1L, Scalar(connection, "SELECT 1"));
    }

    [Fact]
    public void A_write_stopped_by_its_timeout_leaves_nothing_of_its_transaction()
    {
        using var connection = Open();
        Run(connection, "CREATE TABLE t (v)");
        using (var transaction = connection.BeginTransaction())
        {
            Run(connection, "INSERT INTO t VALUES ('before')");
            using var command = Command(connection, "INSERT INTO t WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n) SELECT i FROM n");
            command.CommandTimeout = 1;
            Assert.Throws<TimeoutException>(() => command.ExecuteNonQuery());

            // SQLite has ended the transaction: what follows must not be saved on its own.
            Assert.Throws<InvalidOperationException>(() => Run(connection, "INSERT INTO t VALUES ('after')"));
            transaction.Rollback();
        }

        Assert.Equal(0L, Scalar(connection, "SELECT COUNT(*) FROM t"));
        Run(connection, "INSERT INTO t VALUES ('new')");
    }

    [Fact]
    public async Task Threads_with_a_connection_each_write_to_the_same_file()
    {
        using (var connection = Open())
        {
            Run(connection, "CREATE TABLE t (id INTEGER PRIMARY KEY, w INTEGER)");
        }

        await Task.WhenAll(Enumerable.Range(0, 4).Select(writer => Task.Run(() =>
        {
            for (var i = 0; i < 25; i++)
            {
                using var connection = Open();
                Run(connection, "INSERT INTO t (w) VALUES (@w)", ("@w", writer));
            }
        })));

        using var reader = Open();
        Assert.Equal(100L, Scalar(reader, "SELECT COUNT(*) FROM t"));
        Assert.Equal("ok", Scalar(reader, "PRAGMA integrity_check"));
    }

    // SQLite refuses the change to the WAL mode at once, without waiting, while another connection uses the file.
    [Fact]
    public void Connections_can_create_the_same_file_together()
    {
        for (var round = 0; round < 20; round++)
        {
            var path = Path.Combine(_folder, $"new{round}.db");
            using var start = new Barrier(8);
            var threads = Enumerable.Range(0, 8).Select(id => Task.Factory.StartNew(
                () =>
                {
                    start.SignalAndWait();
                    using var connection = Open(path);
                    Run(connection, "CREATE TABLE IF NOT EXISTS t (v)");
                    Run(connection, "INSERT INTO t VALUES (@id)", ("@id", id));
                },
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default)).ToArray();
            Task.WaitAll(threads);

            using var reader = Open(path);
            Assert.Equal(8L, Scalar(reader, "SELECT COUNT(*) FROM t"));
            Assert.Equal("wal", Scalar(reader, "PRAGMA journal_mode"));
        }
    }

    [Fact]
    public void Regexp_works_and_reports_a_wrong_pattern()
    {
        using var connection = Open(":memory:");
        Assert.Equal(1L, Scalar(connection, "SELECT 'caffè 12' REGEXP '^caff. \\d+$'"));
        Assert.Equal(0L, Scalar(connection, "SELECT 'tea' REGEXP '^c'"));
        Assert.Equal(0L, Scalar(connection, "SELECT NULL REGEXP '^c'")); // as on Turso Cloud
        Assert.Throws<TursoException>(() => Scalar(connection, "SELECT 'x' REGEXP '('"));
        Assert.Equal(1L, Scalar(connection, "SELECT 1"));
    }

    [Fact]
    public void A_file_that_cannot_be_opened_is_reported_and_released()
    {
        Assert.Equal("SQLITE_CANTOPEN", Assert.Throws<TursoException>(() => Open(Path.Combine(_folder, "missing", "app.db"))).SqliteCode);
        File.WriteAllText(FilePath, new string('x', 8192));
        Assert.Equal("SQLITE_NOTADB", Assert.Throws<TursoException>(() =>
        {
            using var connection = Open();
            Scalar(connection, "SELECT COUNT(*) FROM sqlite_master");
        }).SqliteCode);
    }

    [Fact]
    public void A_token_never_goes_with_a_file()
    {
        using var connection = new TursoSqliteDataSource($"Data Source={FilePath};Token=secret").CreateConnection();
        var error = Assert.Throws<ArgumentException>(connection.Open);
        Assert.DoesNotContain("secret", error.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public void ON_CONFLICT_ROLLBACK_does_not_let_the_rest_of_the_transaction_be_saved()
    {
        using var connection = Open();
        Run(connection, "CREATE TABLE t (id INTEGER PRIMARY KEY)");
        Run(connection, "INSERT INTO t VALUES (1)");
        using (var transaction = connection.BeginTransaction())
        {
            Run(connection, "INSERT INTO t VALUES (2)");
            Assert.Equal("SQLITE_CONSTRAINT", Assert.Throws<TursoException>(() => Run(connection, "INSERT OR ROLLBACK INTO t VALUES (1)")).SqliteCode);
            Assert.Throws<InvalidOperationException>(() => Run(connection, "INSERT INTO t VALUES (3)"));
            Assert.Throws<InvalidOperationException>(transaction.Commit);
        }

        Assert.Equal("1", Scalar(connection, "SELECT group_concat(id) FROM t"));
    }

    [Fact]
    public async Task Statements_sent_together_stop_when_the_transaction_ends()
    {
        await using var connection = Open();
        Run(connection, "CREATE TABLE t (id INTEGER PRIMARY KEY); INSERT INTO t VALUES (1)");
        await using (connection.BeginTransaction())
        {
            await Assert.ThrowsAsync<TursoException>(() => connection.ExecuteBatchAsync(
                [new("INSERT OR ROLLBACK INTO t VALUES (1)"), new("INSERT INTO t VALUES (2)")]));
        }

        Assert.Equal(1L, Scalar(connection, "SELECT COUNT(*) FROM t"));
    }

    [Fact]
    public void A_script_that_fails_rolls_back_only_a_transaction_of_its_own()
    {
        using var connection = Open();
        Run(connection, "CREATE TABLE t (v)");
        Assert.Throws<TursoException>(() => Run(connection, "BEGIN; INSERT INTO t VALUES (1); INSERT INTO missing VALUES (1); COMMIT"));
        Assert.Equal(0L, Scalar(connection, "SELECT COUNT(*) FROM t"));

        Run(connection, "BEGIN");
        Run(connection, "INSERT INTO t VALUES (2)");
        Assert.Throws<TursoException>(() => Run(connection, "INSERT INTO t VALUES (3); INSERT INTO missing VALUES (1)"));
        Run(connection, "COMMIT");
        Assert.Equal(2L, Scalar(connection, "SELECT COUNT(*) FROM t"));
    }

    [Fact]
    public void A_script_stopped_halfway_by_another_writer_is_not_transient()
    {
        using var writer = Open();
        using var connection = Open();
        Run(writer, "CREATE TABLE t (v); CREATE TEMP TABLE mine (v)");
        Run(connection, "CREATE TEMP TABLE mine (v)");
        using var transaction = writer.BeginImmediateTransaction();
        using var command = Command(connection, "INSERT INTO mine VALUES (1); INSERT INTO t VALUES (1)");
        command.CommandTimeout = 1;
        var error = Assert.Throws<TursoException>(() => command.ExecuteNonQuery());
        Assert.Equal("SQLITE_BUSY", error.SqliteCode);
        Assert.False(error.IsTransient); // the first statement is saved: running the script again would repeat it
        Assert.Equal(1L, Scalar(connection, "SELECT COUNT(*) FROM mine"));
    }

    [Fact]
    public async Task Waiting_for_another_writer_ends_at_the_timeout_and_when_it_is_cancelled()
    {
        using var writer = Open();
        using var connection = Open();
        Run(writer, "CREATE TABLE t (v)");
        using var transaction = writer.BeginImmediateTransaction();

        using var command = Command(connection, "INSERT INTO t VALUES (1)");
        command.CommandTimeout = 1;
        var started = Stopwatch.GetTimestamp();
        Assert.Equal("SQLITE_BUSY", Assert.Throws<TursoException>(() => command.ExecuteNonQuery()).SqliteCode);
        Assert.InRange(Stopwatch.GetElapsedTime(started).TotalSeconds, 0.9, 4);

        command.CommandTimeout = 30;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        started = Stopwatch.GetTimestamp();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.Run(() => command.ExecuteNonQueryAsync(cancellation.Token)));
        Assert.InRange(Stopwatch.GetElapsedTime(started).TotalSeconds, 0, 4);
    }

    [Fact]
    public void A_batch_names_the_statement_that_failed()
    {
        using var connection = Open();
        Run(connection, "CREATE TABLE t (id INTEGER PRIMARY KEY)");
        using var batch = new TursoBatch { Connection = connection };
        foreach (var id in new[] { 1, 1, 2 })
        {
            batch.BatchCommands.Add(new TursoBatchCommand { CommandText = $"INSERT INTO t VALUES ({id})" });
        }

        var error = Assert.Throws<TursoException>(() => batch.ExecuteNonQuery());
        Assert.Contains("statement 1", error.Message, StringComparison.Ordinal);
        Assert.Equal("SQLITE_CONSTRAINT", error.SqliteCode);
        Assert.Equal(1L, Scalar(connection, "SELECT COUNT(*) FROM t"));
    }

    [Fact]
    public void A_savepoint_undoes_what_came_after_it()
    {
        using var connection = Open();
        Run(connection, "CREATE TABLE t (v)");
        using (var transaction = connection.BeginTransaction())
        {
            Run(connection, "INSERT INTO t VALUES (1)");
            transaction.Save("s");
            Run(connection, "INSERT INTO t VALUES (2)");
            transaction.Rollback("s");
            transaction.Commit();
        }

        Assert.Equal("1", Scalar(connection, "SELECT group_concat(v) FROM t"));
    }

    [Fact]
    public void A_statement_is_described_without_running_it()
    {
        using var connection = Open();
        Run(connection, "CREATE TABLE t (id INTEGER, name TEXT)");
        using var command = Command(connection, "INSERT INTO t VALUES (1, 'a') RETURNING id, name");
        using (var reader = command.ExecuteReader(System.Data.CommandBehavior.SchemaOnly))
        {
            Assert.Equal(["id", "name"], reader.GetColumnSchema().Select(c => c.ColumnName));
            Assert.False(reader.Read());
        }

        Assert.Equal(0L, Scalar(connection, "SELECT COUNT(*) FROM t"));
    }
}
