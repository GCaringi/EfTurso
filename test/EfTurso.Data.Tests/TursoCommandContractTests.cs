using System.Data;
using EfTurso.TestInfrastructure;
using Xunit;

namespace EfTurso.Data.Tests;

/// <summary>
/// ADO.NET contracts of <see cref="TursoCommand" />: transaction association, <c>CommandType</c> and
/// <c>ExecuteScalar</c> NULL handling (#20).
/// </summary>
public class TursoCommandContractTests
{
    [Fact]
    public void CommandType_defaults_to_Text_and_accepts_Text()
    {
        var command = new TursoCommand();

        Assert.Equal(CommandType.Text, command.CommandType);
        command.CommandType = CommandType.Text;
    }

    [Theory]
    [InlineData(CommandType.StoredProcedure)]
    [InlineData(CommandType.TableDirect)]
    public void CommandType_other_than_Text_is_rejected(CommandType type)
    {
        var command = new TursoCommand();

        Assert.Throws<ArgumentException>(() => command.CommandType = type);
        Assert.Equal(CommandType.Text, command.CommandType);
    }

    [Fact]
    public void ExecuteNonQuery_count_is_clamped_instead_of_overflowing()
    {
        Assert.Equal(int.MaxValue, TursoCommand.ToInt32(long.MaxValue));
        Assert.Equal(0, TursoCommand.ToInt32(-1));
        Assert.Equal(7, TursoCommand.ToInt32(7));
    }

    [TursoFact]
    public void ExecuteScalar_returns_null_for_no_rows_and_DBNull_for_a_NULL_value()
    {
        using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        connection.Open();

        using var none = connection.CreateCommand();
        none.CommandText = "SELECT 1 WHERE 0";
        Assert.Null(none.ExecuteScalar());

        using var nul = connection.CreateCommand();
        nul.CommandText = "SELECT NULL";
        Assert.Same(DBNull.Value, nul.ExecuteScalar());

        using var value = connection.CreateCommand();
        value.CommandText = "SELECT 42";
        Assert.Equal(42L, value.ExecuteScalar());
    }

    [TursoFact]
    public async Task ExecuteScalarAsync_returns_null_for_no_rows_and_DBNull_for_a_NULL_value()
    {
        using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        await connection.OpenAsync();

        using var none = connection.CreateCommand();
        none.CommandText = "SELECT 1 WHERE 0";
        Assert.Null(await none.ExecuteScalarAsync());

        using var nul = connection.CreateCommand();
        nul.CommandText = "SELECT NULL";
        Assert.Same(DBNull.Value, await nul.ExecuteScalarAsync());
    }

    [TursoFact]
    public void A_command_on_a_connection_with_a_pending_transaction_needs_that_transaction()
    {
        using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        connection.Open();
        using var transaction = connection.BeginTransaction();

        using var without = connection.CreateCommand();
        without.CommandText = "SELECT 1";
        Assert.Throws<InvalidOperationException>(() => without.ExecuteScalar());

        using var with = connection.CreateCommand();
        with.CommandText = "SELECT 1";
        with.Transaction = transaction;
        Assert.Equal(1L, with.ExecuteScalar());
    }

    [TursoFact]
    public void A_command_with_a_completed_transaction_is_rejected()
    {
        using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        connection.Open();
        var transaction = connection.BeginTransaction();
        transaction.Commit();

        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";
        command.Transaction = transaction;
        Assert.Throws<InvalidOperationException>(() => command.ExecuteScalar());

        // Once the transaction is over, a command without one is fine again.
        command.Transaction = null;
        Assert.Equal(1L, command.ExecuteScalar());
    }

    [TursoFact]
    public void A_command_with_the_transaction_of_another_connection_is_rejected()
    {
        using var first = new TursoConnection(TursoTestTarget.ConnectionString);
        using var second = new TursoConnection(TursoTestTarget.ConnectionString);
        first.Open();
        second.Open();
        using var foreign = first.BeginTransaction();

        using var command = second.CreateCommand();
        command.CommandText = "SELECT 1";
        command.Transaction = foreign;
        Assert.Throws<InvalidOperationException>(() => command.ExecuteScalar());
    }

    [TursoFact]
    public void BeginTransaction_while_one_is_pending_is_rejected_and_works_again_after_it_ends()
    {
        using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        connection.Open();

        var first = connection.BeginTransaction();
        Assert.Throws<InvalidOperationException>(() => connection.BeginTransaction());
        first.Rollback();

        using var second = connection.BeginTransaction();
        second.Rollback();
    }

    [TursoFact]
    public async Task BeginTransactionAsync_while_one_is_pending_is_rejected_and_disposing_frees_the_connection()
    {
        await using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        await connection.OpenAsync();

        var first = await connection.BeginTransactionAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await connection.BeginTransactionAsync());
        await first.DisposeAsync();

        await using var second = await connection.BeginTransactionAsync();
        await second.RollbackAsync();
    }

    [TursoFact]
    public void Closing_the_connection_forgets_the_pending_transaction()
    {
        using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        connection.Open();
        connection.BeginTransaction();

        connection.Close();
        connection.Open();

        using var transaction = connection.BeginTransaction();
        transaction.Rollback();
    }
}
