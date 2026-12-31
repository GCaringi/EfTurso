using System.Data;
using System.Data.Common;
using EfTurso.TestInfrastructure;

namespace EfTurso.Client.Tests;

/// <summary>
/// ADO.NET contracts of <see cref="TursoConnection" />, the provider factory and <see cref="TursoBatch" /> (#35).
/// </summary>
public class TursoConnectionContractTests
{
    // Nothing listens here: anything that needs the server fails, anything that does not, works.
    private const string Unreachable = "Server=http://127.0.0.1:1";

    // ---- connection string, state, Open

    [Fact]
    public void ConnectionString_cannot_change_while_the_connection_is_open()
    {
        using var connection = new TursoConnection(Unreachable);

        connection.ConnectionString = "Server=http://127.0.0.1:2"; // closed: fine
        connection.Open();

        Assert.Throws<InvalidOperationException>(() => connection.ConnectionString = Unreachable);

        connection.Close();
        connection.ConnectionString = Unreachable; // closed again: fine
    }

    [Fact]
    public void Open_and_Close_raise_StateChange_once_each()
    {
        using var connection = new TursoConnection(Unreachable);
        var changes = new List<(ConnectionState Original, ConnectionState Current)>();
        connection.StateChange += (_, e) => changes.Add((e.OriginalState, e.CurrentState));

        connection.Open();
        connection.Open();   // already open: no event
        connection.Close();
        connection.Close();  // already closed: no event

        Assert.Equal(
            [(ConnectionState.Closed, ConnectionState.Open), (ConnectionState.Open, ConnectionState.Closed)],
            changes);
    }

    [Fact]
    public void Dispose_raises_the_closing_StateChange()
    {
        var connection = new TursoConnection(Unreachable);
        var states = new List<ConnectionState>();
        connection.StateChange += (_, e) => states.Add(e.CurrentState);
        connection.Open();

        connection.Dispose();

        Assert.Equal([ConnectionState.Open, ConnectionState.Closed], states);
    }

    [Fact]
    public void Open_does_not_contact_the_server_the_first_command_does()
    {
        using var connection = new TursoConnection(Unreachable);

        connection.Open(); // succeeds although nothing listens: it only validates the connection string
        Assert.Equal(ConnectionState.Open, connection.State);

        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";
        Assert.ThrowsAny<HttpRequestException>(() => command.ExecuteScalar());
    }

    [Fact]
    public void ServerVersion_on_a_closed_connection_throws_InvalidOperationException()
    {
        using var connection = new TursoConnection(Unreachable);

        Assert.Throws<InvalidOperationException>(() => connection.ServerVersion);
    }

    [TursoFact]
    public void ServerVersion_is_the_sqlite_version_of_the_server()
    {
        using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        connection.Open();

        var version = connection.ServerVersion;

        Assert.Matches(@"^\d+\.\d+\.\d+", version);
        Assert.Same(version, connection.ServerVersion); // asked once per open connection
    }

    [TursoFact]
    public void ServerVersion_can_be_read_for_the_first_time_inside_a_transaction()
    {
        using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        connection.Open();
        using var transaction = connection.BeginTransaction();

        Assert.Matches(@"^\d+\.\d+\.\d+", connection.ServerVersion);

        using var command = new TursoCommand("SELECT 1", connection, transaction);
        Assert.Equal(1L, command.ExecuteScalar()); // the transaction goes on
        transaction.Commit();
    }

    // ---- functions of the application

    [Fact]
    public void A_server_cannot_call_a_function_of_the_application()
    {
        using var connection = new TursoConnection(Unreachable);
        Assert.Contains("local file", Assert.Throws<NotSupportedException>(() => connection.CreateFunction("f", () => 1)).Message, StringComparison.Ordinal);
        connection.Open();
        Assert.Throws<NotSupportedException>(() => connection.CreateFunction("f", () => 1));
        Assert.Throws<NotSupportedException>(() => connection.CreateAggregate("f", 0, (int count) => count + 1));
        Assert.Throws<NotSupportedException>(() => connection.CreateCollation("C", string.CompareOrdinal));

        // The address can come after the function.
        using var later = new TursoConnection();
        later.CreateFunction("f", () => 1);
        later.ConnectionString = Unreachable;
        Assert.Throws<NotSupportedException>(later.Open);
        Assert.Equal(ConnectionState.Closed, later.State);
    }

    // ---- isolation level

    [Theory]
    [InlineData(IsolationLevel.Chaos)]
    [InlineData((IsolationLevel)12345)]
    public void BeginTransaction_rejects_unsupported_isolation_levels_before_any_request(IsolationLevel level)
    {
        using var connection = new TursoConnection(Unreachable);
        connection.Open();

        Assert.ThrowsAny<ArgumentException>(() => connection.BeginTransaction(level));
    }

    [Theory]
    [InlineData(IsolationLevel.Unspecified)]
    [InlineData(IsolationLevel.ReadCommitted)]
    [InlineData(IsolationLevel.RepeatableRead)]
    [InlineData(IsolationLevel.Serializable)]
    public void Defined_isolation_levels_run_as_Serializable_and_say_so(IsolationLevel requested)
    {
        if (!TursoTestTarget.IsAvailable)
        {
            return; // needs sqld: TursoFact cannot take a parameter list, so skip by hand
        }

        using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        connection.Open();
        using var transaction = connection.BeginTransaction(requested);

        Assert.Equal(IsolationLevel.Serializable, transaction.IsolationLevel);
    }

    // ---- factory

    [Fact]
    public void The_factory_creates_the_provider_objects()
    {
        var factory = TursoFactory.Instance;

        Assert.IsType<TursoConnection>(factory.CreateConnection());
        Assert.IsType<TursoCommand>(factory.CreateCommand());
        Assert.IsType<TursoParameter>(factory.CreateParameter());
        Assert.IsType<TursoConnectionStringBuilder>(factory.CreateConnectionStringBuilder());
        Assert.True(factory.CanCreateBatch);
        Assert.IsType<TursoBatch>(factory.CreateBatch());
        Assert.IsType<TursoBatchCommand>(factory.CreateBatchCommand());
    }

    [Fact]
    public void A_connection_knows_its_factory_and_the_factory_can_be_registered_by_name()
    {
        using var connection = new TursoConnection(Unreachable);
        Assert.Same(TursoFactory.Instance, DbProviderFactories.GetFactory(connection));

        const string invariantName = "EfTurso.Client.Tests.Registration";
        DbProviderFactories.RegisterFactory(invariantName, TursoFactory.Instance);
        try
        {
            Assert.Same(TursoFactory.Instance, DbProviderFactories.GetFactory(invariantName));
        }
        finally
        {
            DbProviderFactories.UnregisterFactory(invariantName);
        }
    }

    // ---- batch: validation

    [Fact]
    public void A_connection_creates_a_batch_bound_to_itself()
    {
        using var connection = new TursoConnection(Unreachable);

        Assert.True(connection.CanCreateBatch);
        using var batch = connection.CreateBatch();

        Assert.IsType<TursoBatch>(batch);
        Assert.Same(connection, batch.Connection);
    }

    [Fact]
    public void A_batch_needs_a_connection_and_commands_and_only_accepts_its_own_command_type()
    {
        using var batch = new TursoBatch();

        batch.BatchCommands.Add(new TursoBatchCommand("SELECT 1"));
        Assert.Throws<InvalidOperationException>(() => batch.ExecuteNonQuery()); // no connection

        using var connection = new TursoConnection(Unreachable);
        batch.Connection = connection;
        batch.BatchCommands.Clear();
        Assert.Throws<InvalidOperationException>(() => batch.ExecuteNonQuery()); // no commands

        Assert.Throws<ArgumentException>(() => batch.BatchCommands.Add(new ForeignBatchCommand()));
        Assert.Throws<ArgumentException>(() => batch.Connection = new ForeignConnection());
        Assert.Throws<ArgumentException>(() => new TursoBatchCommand().CommandType = CommandType.StoredProcedure);
        Assert.Throws<ArgumentOutOfRangeException>(() => batch.Timeout = -1);
    }

    private sealed class ForeignBatchCommand : DbBatchCommand
    {
        public override string CommandText { get; set; } = string.Empty;
        public override CommandType CommandType { get; set; }
        public override int RecordsAffected => 0;
        protected override DbParameterCollection DbParameterCollection => throw new NotSupportedException();
    }

    private sealed class ForeignConnection : DbConnection
    {
        [System.Diagnostics.CodeAnalysis.AllowNull]
        public override string ConnectionString { get; set; } = string.Empty;
        public override string Database => string.Empty;
        public override string DataSource => string.Empty;
        public override string ServerVersion => string.Empty;
        public override ConnectionState State => ConnectionState.Closed;
        public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();
        public override void Close() { }
        public override void Open() => throw new NotSupportedException();
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();
        protected override DbCommand CreateDbCommand() => throw new NotSupportedException();
    }

    // ---- multi result set reader

    [Fact]
    public void A_reader_over_several_result_sets_moves_with_NextResult()
    {
        using var reader = new TursoDataReader(
            [
                new ReaderResultSet(["a"], null, [new object?[] { 1L }, new object?[] { 2L }]),
                new ReaderResultSet(["x", "y"], null, [new object?[] { "p", "q" }]),
            ],
            recordsAffected: 3);

        Assert.Equal(3, reader.RecordsAffected);
        Assert.Equal(1, reader.FieldCount);
        Assert.True(reader.Read());
        Assert.Equal(1L, reader.GetInt64(0));

        Assert.True(reader.NextResult());
        Assert.Equal(2, reader.FieldCount);
        Assert.Equal(1, reader.GetOrdinal("y")); // the ordinal map follows the current result set
        Assert.True(reader.Read());              // positioned before the first row again
        Assert.Equal("q", reader.GetString(1));
        Assert.False(reader.Read());

        Assert.False(reader.NextResult());
    }

    // ---- batch execution (against sqld)

    private static TursoBatchCommand Insert(string table, long id)
    {
        var command = new TursoBatchCommand($"INSERT INTO {table} (id) VALUES (:id)");
        command.Parameters.Add(new TursoParameter { ParameterName = ":id", Value = id });
        return command;
    }

    private static void Run(TursoConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static long Count(TursoConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {table}";
        return (long)command.ExecuteScalar()!;
    }

    [TursoFact]
    public async Task A_batch_runs_its_statements_and_reports_the_rows_affected()
    {
        var table = "batch_basic_" + Guid.NewGuid().ToString("N")[..8];
        using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        connection.Open();
        Run(connection, $"CREATE TABLE {table} (id INTEGER)");
        try
        {
            using var batch = connection.CreateBatch();
            batch.BatchCommands.Add(Insert(table, 1));
            batch.BatchCommands.Add(Insert(table, 2));
            batch.BatchCommands.Add(new TursoBatchCommand($"UPDATE {table} SET id = id + 10"));

            Assert.Equal(4, batch.ExecuteNonQuery());
            Assert.Equal([1, 1, 2], batch.BatchCommands.Select(c => c.RecordsAffected));
            Assert.Equal(2, Count(connection, table));

            // Runs again: two more inserts, and the update now touches the four rows.
            Assert.Equal(6, await batch.ExecuteNonQueryAsync());
            Assert.Equal(4, Count(connection, table));
        }
        finally
        {
            Run(connection, $"DROP TABLE IF EXISTS {table}");
        }
    }

    [TursoFact]
    public async Task A_batch_returns_scalar_and_one_result_set_per_statement_that_returns_columns()
    {
        var table = "batch_read_" + Guid.NewGuid().ToString("N")[..8];
        using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        connection.Open();
        Run(connection, $"CREATE TABLE {table} (id INTEGER)");
        try
        {
            using var batch = connection.CreateBatch();
            batch.BatchCommands.Add(Insert(table, 7)); // no columns: no result set
            batch.BatchCommands.Add(new TursoBatchCommand($"SELECT id FROM {table}"));
            batch.BatchCommands.Add(new TursoBatchCommand("SELECT 'a', 'b'"));

            Assert.Equal(7L, batch.ExecuteScalar());
            Assert.Equal(7L, await batch.ExecuteScalarAsync());

            await using var reader = await batch.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(7L, reader.GetInt64(0));
            Assert.True(await reader.NextResultAsync());
            Assert.True(await reader.ReadAsync());
            Assert.Equal("b", reader.GetString(1));
            Assert.False(await reader.NextResultAsync());
        }
        finally
        {
            Run(connection, $"DROP TABLE IF EXISTS {table}");
        }
    }

    [TursoFact]
    public void A_batch_stops_at_the_first_failing_statement_and_names_it()
    {
        var table = "batch_fail_" + Guid.NewGuid().ToString("N")[..8];
        using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        connection.Open();
        Run(connection, $"CREATE TABLE {table} (id INTEGER PRIMARY KEY)");
        try
        {
            using var batch = connection.CreateBatch();
            batch.BatchCommands.Add(Insert(table, 1));
            batch.BatchCommands.Add(Insert(table, 1)); // primary key violation, found when it runs
            batch.BatchCommands.Add(Insert(table, 3));

            var ex = Assert.Throws<HranaException>(() => batch.ExecuteNonQuery());

            Assert.Equal("SQLITE_CONSTRAINT", ex.HranaCode);
            Assert.Contains("statement 1", ex.Message, StringComparison.Ordinal);
            Assert.Equal(1, Count(connection, table)); // the first ran, the third was skipped
        }
        finally
        {
            Run(connection, $"DROP TABLE IF EXISTS {table}");
        }
    }

    [TursoFact]
    public void A_statement_that_does_not_parse_fails_the_batch()
    {
        var table = "batch_parse_" + Guid.NewGuid().ToString("N")[..8];
        using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        connection.Open();
        Run(connection, $"CREATE TABLE {table} (id INTEGER)");
        try
        {
            using var batch = connection.CreateBatch();
            batch.BatchCommands.Add(Insert(table, 1));
            batch.BatchCommands.Add(new TursoBatchCommand("THIS IS NOT SQL"));

            Assert.Throws<HranaException>(() => batch.ExecuteNonQuery());

            // A local sqld rejects the whole batch before running it (0 rows); Turso Cloud runs the statements before the
            // bad one (1 row). Either way the batch failed and the statements after the bad one did not run.
            Assert.InRange(Count(connection, table), 0, 1);
        }
        finally
        {
            Run(connection, $"DROP TABLE IF EXISTS {table}");
        }
    }

    [TursoFact]
    public void A_batch_in_a_transaction_commits_or_rolls_back_as_a_whole_and_needs_the_transaction()
    {
        var table = "batch_tx_" + Guid.NewGuid().ToString("N")[..8];
        using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        connection.Open();
        Run(connection, $"CREATE TABLE {table} (id INTEGER)");
        try
        {
            using var transaction = connection.BeginTransaction();
            using var batch = connection.CreateBatch();
            batch.BatchCommands.Add(Insert(table, 1));
            batch.BatchCommands.Add(Insert(table, 2));

            Assert.Throws<InvalidOperationException>(() => batch.ExecuteNonQuery()); // transaction not assigned

            batch.Transaction = transaction;
            Assert.Equal(2, batch.ExecuteNonQuery());
            transaction.Rollback();

            Assert.Equal(0, Count(connection, table));
        }
        finally
        {
            Run(connection, $"DROP TABLE IF EXISTS {table}");
        }
    }
}
