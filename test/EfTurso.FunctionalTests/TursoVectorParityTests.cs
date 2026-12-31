#if !TURSO_DATABASE
using System.Globalization;
using EfTurso.Data;
using EfTurso.TestInfrastructure;

namespace EfTurso.FunctionalTests;

/// <summary>
/// The vector functions of a SQLite file (#283) give what libSQL gives: the same bytes, and the same distances but for the
/// last digits, because a server may sum the values in another order.
/// </summary>
[Collection("Cloud")]
public class TursoVectorParityTests
{
    [TursoTheory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(384)]
    [InlineData(1536)]
    public async Task A_file_gives_what_libSQL_gives(int length)
    {
        if (TursoTestTarget.IsLocalFile)
        {
            return; // there is nothing to compare it with
        }

        await using var server = new TursoConnection(TursoTestTarget.ConnectionString);
        await using var file = new TursoSqliteDataSource("Data Source=:memory:").CreateConnection();
        await server.OpenAsync();
        await file.OpenAsync();
        var random = new Random(length);
        for (var i = 0; i < 5; i++)
        {
            var (left, right) = (Text(random, length), Text(random, length));
            var expected = await ReadAsync(server, left, right);
            var actual = await ReadAsync(file, left, right);

            Assert.Equal((byte[])expected[0], (byte[])actual[0]);
            Assert.Equal(expected[1], actual[1]);
            Assert.Equal((double)expected[2], (double)actual[2], 1e-5);
            Assert.Equal((double)expected[3], (double)actual[3], 1e-4 * Math.Max(1, (double)expected[3]));
        }
    }

    private static string Text(Random random, int length)
        => "[" + string.Join(", ", Enumerable.Range(0, length).Select(_ => ((random.NextDouble() * 2) - 1).ToString("R", CultureInfo.InvariantCulture))) + "]";

    private static async Task<object[]> ReadAsync(TursoConnection connection, string left, string right)
    {
        await using var command = new TursoCommand(
            "SELECT vector32(@l), vector_extract(vector32(@l)), vector_distance_cos(vector32(@l), @r), vector_distance_l2(@l, vector32(@r))", connection);
        command.Parameters.Add(new TursoParameter { ParameterName = "@l", Value = left });
        command.Parameters.Add(new TursoParameter { ParameterName = "@r", Value = right });
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        var values = new object[4];
        reader.GetValues(values);
        return values;
    }
}
#endif
