using System.Data;
using System.Data.Common;
using EfTurso.TestInfrastructure;

namespace EfTurso.Client.Tests;

/// <summary>The ADO.NET members that return the types of the provider, and the constructors (#276).</summary>
public class TursoTypedMembersTests
{
    private sealed class ForeignTransaction : DbTransaction
    {
        public override IsolationLevel IsolationLevel => IsolationLevel.Serializable;
        protected override DbConnection? DbConnection => null;
        public override void Commit() { }
        public override void Rollback() { }
    }

    private static TursoConnection OpenConnection()
    {
        // Nothing listens there: opening a connection and beginning a transaction send nothing.
        var connection = new TursoConnection("Server=http://localhost:9");
        connection.Open();
        return connection;
    }

    [Fact]
    public void A_command_takes_text_connection_and_transaction_in_its_constructor()
    {
        using var connection = OpenConnection();
        using TursoTransaction transaction = connection.BeginTransaction();

        using var command = new TursoCommand("SELECT 1", connection, transaction);
        using var onlyText = new TursoCommand("SELECT 2");

        Assert.Equal("SELECT 1", command.CommandText);
        Assert.Same(connection, command.Connection);
        Assert.Same(transaction, command.Transaction);
        Assert.Equal("SELECT 2", onlyText.CommandText);
        Assert.Null(onlyText.Connection);
        Assert.Null(onlyText.Transaction);
    }

    [Fact]
    public async Task The_members_of_the_base_classes_give_the_same_objects()
    {
        using var connection = OpenConnection();
        using TursoCommand command = connection.CreateCommand();
        DbCommand untyped = command;
        command.Parameters.Add(command.CreateParameter());

        await using (TursoTransaction transaction = await connection.BeginTransactionAsync())
        {
            untyped.Transaction = transaction;
            Assert.Same(transaction, command.Transaction);
            Assert.Same(transaction, untyped.Transaction);
        }

        Assert.Same(connection, command.Connection);
        Assert.Same(command.Parameters, untyped.Parameters);
        await using var second = await ((DbConnection)connection).BeginTransactionAsync(IsolationLevel.ReadCommitted);
        Assert.IsType<TursoTransaction>(second);
        Assert.Throws<InvalidOperationException>(() => connection.BeginTransaction());
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await connection.BeginTransactionAsync());
    }

    [Fact]
    public async Task BeginTransactionAsync_honours_the_token_and_the_isolation_level()
    {
        using var connection = OpenConnection();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await connection.BeginTransactionAsync(new CancellationToken(true)));
        await Assert.ThrowsAsync<ArgumentException>(async () => await connection.BeginTransactionAsync(IsolationLevel.Chaos));
        Assert.Throws<ArgumentException>(() => connection.BeginTransaction(IsolationLevel.Chaos));

        Assert.Null(connection.CurrentTransaction);
    }

    [Fact]
    public void A_transaction_of_another_provider_is_rejected_when_it_is_assigned()
    {
        using DbCommand command = new TursoCommand();

        var ex = Assert.Throws<ArgumentException>(() => command.Transaction = new ForeignTransaction());

        Assert.Contains(nameof(TursoTransaction), ex.Message, StringComparison.Ordinal);
        Assert.Null(command.Transaction);
    }

    [Fact]
    public void A_parameter_takes_name_and_value_in_its_constructor()
    {
        Assert.Equal(("@id", "x"), (new TursoParameter("@id", "x").ParameterName, new TursoParameter("@id", "x").Value));
        Assert.Null(new TursoParameter("@id", null).Value);
        Assert.Equal(5L, new TursoParameter("@id", 5L).Value);
        Assert.Equal(string.Empty, new TursoParameter(null, 1).ParameterName);
    }

    // C# converts a constant zero to an enum, so it would choose the constructor with the type and the value would be NULL.
    [Fact]
    public void A_constant_zero_is_a_value_and_never_a_type()
    {
        Assert.Equal(0, new TursoParameter("@count", 0).Value);

        Assert.Throws<ArgumentException>(() => new TursoParameter("@count", 0L));
        Assert.Throws<ArgumentException>(() => new TursoParameterCollection().Add("@count", 0));
        Assert.Equal(0L, new TursoParameter("@count", (object)0L).Value);
        Assert.Equal(0, new TursoParameterCollection().AddWithValue("@count", 0).Value);
    }

    // The constructor with an int must not convert the types that C# widens to it.
    [Fact]
    public void A_value_keeps_its_type()
    {
        Assert.Equal('x', new TursoParameter("@v", 'x').Value);
        Assert.Equal(DayOfWeek.Monday, new TursoParameter("@v", DayOfWeek.Monday).Value);
        Assert.Equal(true, new TursoParameter("@v", true).Value);
        Assert.Equal(1.5, new TursoParameter("@v", 1.5).Value);
        Assert.Equal((int?)null, new TursoParameter("@v", (int?)null).Value);

        using var command = new TursoCommand("SELECT @v");
        command.Parameters.Add(new TursoParameter("@v", 'x'));
        Assert.Equal("x", Assert.Single(command.BuildNamedArgs()).Value.AsText);
    }

    [Fact]
    public void A_parameter_with_a_type_gets_its_value_later()
    {
        var parameters = new TursoParameterCollection();

        var parameter = parameters.Add("@id", DbType.Int64);
        parameter.Value = 3;

        Assert.Same(parameter, parameters["id"]);
        Assert.Equal(DbType.Int64, parameter.DbType);
        Assert.Equal(DbType.String, new TursoParameter().DbType);
        Assert.Equal(DbType.String, new TursoParameter("@id", 3).DbType);
    }

    [Fact]
    public void The_indexers_of_the_collection_are_typed()
    {
        var parameters = new TursoParameterCollection { new TursoParameter("@a", 1), new TursoParameter("@b", 2) };

        TursoParameter first = parameters[0];
        parameters[":b"] = new TursoParameter("@c", 3);
        parameters[0] = new TursoParameter("@d", 4);

        Assert.Equal("@a", first.ParameterName);
        Assert.Equal([("@d", (object?)4), ("@c", 3)], parameters.Items.Select(p => (p.ParameterName, p.Value)));
        Assert.Throws<IndexOutOfRangeException>(() => parameters["b"]);
        Assert.Throws<ArgumentException>(() => parameters[0] = new TursoParameter("c", 5));
        Assert.Throws<ArgumentNullException>(() => parameters[0] = null!);
    }

    // Applying them would change what is stored: a value cut to Size, or converted to another type.
    [Fact]
    public void DbType_and_Size_do_not_change_the_value()
    {
        using var command = new TursoCommand("SELECT @a, @b");
        command.Parameters.Add(new TursoParameter("@a", "long text") { Size = 2 });
        command.Parameters.Add(new TursoParameter("@b", "7") { DbType = DbType.Int64 });

        Assert.Equal(["long text", "7"], command.BuildNamedArgs().Select(a => a.Value.AsText));
    }

    private static TursoDataReader Reader(object? value)
    {
        var reader = new TursoDataReader(["v"], null, [[value]]);
        Assert.True(reader.Read());
        return reader;
    }

    [Fact]
    public void The_reader_has_GetDateTimeOffset_and_GetTimeSpan()
    {
        Assert.Equal(new DateTimeOffset(2026, 12, 30, 9, 5, 0, TimeSpan.FromHours(2)), Reader("2026-12-30 09:05:00+02:00").GetDateTimeOffset(0));
        Assert.Equal(new DateTimeOffset(2026, 12, 30, 9, 5, 0, TimeSpan.Zero), Reader("2026-12-30 09:05:00").GetDateTimeOffset(0));
        Assert.Equal(new DateTimeOffset(2000, 1, 1, 12, 0, 0, TimeSpan.Zero), Reader(2451545L).GetDateTimeOffset(0));
        Assert.Equal(new TimeSpan(1, 2, 3, 4), Reader("1.02:03:04").GetTimeSpan(0));
        Assert.Equal(TimeSpan.FromHours(36), Reader(1.5).GetTimeSpan(0));
        Assert.Throws<InvalidCastException>(() => Reader(null).GetDateTimeOffset(0));
        Assert.Throws<InvalidCastException>(() => Reader(null).GetTimeSpan(0));
    }

    [Fact]
    public void GetTextReader_reads_text_and_an_empty_text_for_NULL()
    {
        Assert.Equal("hello", Reader("hello").GetTextReader(0).ReadToEnd());
        Assert.Equal("", Reader(null).GetTextReader(0).ReadToEnd());
        Assert.Throws<InvalidCastException>(() => Reader(new byte[] { 1 }).GetTextReader(0));
    }

    [TursoFact]
    public async Task A_query_needs_no_cast()
    {
        await using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var command = new TursoCommand("SELECT @zero, @span, @when", connection, transaction);
        command.Parameters.Add(new TursoParameter("@zero", 0));
        command.Parameters.Add("@span", DbType.Time).Value = TimeSpan.FromMinutes(90);
        command.Parameters.AddWithValue("@when", new DateTimeOffset(2026, 12, 30, 9, 5, 0, TimeSpan.FromHours(1)));

        await using (TursoDataReader reader = await command.ExecuteReaderAsync())
        {
            Check(reader, await reader.ReadAsync());
        }

        using (TursoDataReader reader = command.ExecuteReader(CommandBehavior.SingleRow))
        {
            Check(reader, reader.Read());
        }

        await transaction.CommitAsync();

        static void Check(TursoDataReader reader, bool hasRow)
        {
            Assert.True(hasRow);
            Assert.False(reader.IsDBNull(0));
            Assert.Equal(0, reader.GetInt32(0));
            Assert.Equal(TimeSpan.FromMinutes(90), reader.GetTimeSpan(1));
            Assert.Equal(new DateTimeOffset(2026, 12, 30, 9, 5, 0, TimeSpan.FromHours(1)), reader.GetDateTimeOffset(2));
        }
    }
}
