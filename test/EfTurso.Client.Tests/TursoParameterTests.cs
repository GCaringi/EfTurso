using System.Data;

namespace EfTurso.Client.Tests;

public class TursoParameterTests
{
    [Fact]
    public void Direction_DefaultsToInput()
    {
        Assert.Equal(ParameterDirection.Input, new TursoParameter().Direction);
    }

    [Fact]
    public void Names_DefaultToEmptyAndNullBecomesEmpty()
    {
        var parameter = new TursoParameter();
        Assert.Equal(string.Empty, parameter.ParameterName);
        Assert.Equal(string.Empty, parameter.SourceColumn);

        parameter.ParameterName = null;
        Assert.Equal(string.Empty, parameter.ParameterName);
    }

    [Theory]
    [InlineData(ParameterDirection.Output)]
    [InlineData(ParameterDirection.InputOutput)]
    [InlineData(ParameterDirection.ReturnValue)]
    public void Execute_RejectsNonInputDirections(ParameterDirection direction)
    {
        var command = new TursoCommand { CommandText = "SELECT :p" };
        command.Parameters.Add(new TursoParameter { ParameterName = "p", Value = 1, Direction = direction });

        Assert.Throws<NotSupportedException>(() => command.BuildNamedArgs());
    }
}
