using Xunit;

namespace EfTurso.Data.Tests;

/// <summary>Command, batch and transaction get their client through <c>GetOpenClient()</c> and fail the same way on a closed connection (#31).</summary>
public class TursoOpenClientTests
{
    private const string Unreachable = "Server=http://127.0.0.1:1";

    [Fact]
    public void A_closed_connection_has_no_client()
    {
        using var connection = new TursoConnection(Unreachable);

        var ex = Assert.Throws<InvalidOperationException>(connection.GetOpenClient);

        Assert.Equal("The connection is not open.", ex.Message);
    }

    [Fact]
    public void A_command_on_a_closed_connection_fails_before_any_request()
    {
        using var connection = new TursoConnection(Unreachable);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";

        Assert.Throws<InvalidOperationException>(() => command.ExecuteNonQuery());
        Assert.ThrowsAsync<InvalidOperationException>(() => command.ExecuteScalarAsync()).GetAwaiter().GetResult();
    }

    [Fact]
    public void A_command_without_text_is_rejected_by_both_paths()
    {
        using var connection = new TursoConnection(Unreachable);
        connection.Open();
        using var command = connection.CreateCommand();

        Assert.Equal("CommandText is empty.", Assert.Throws<InvalidOperationException>(() => command.ExecuteNonQuery()).Message);
        Assert.Equal("CommandText is empty.", Assert.ThrowsAsync<InvalidOperationException>(() => command.ExecuteNonQueryAsync()).GetAwaiter().GetResult().Message);
    }
}
