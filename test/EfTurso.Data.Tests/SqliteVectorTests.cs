using System.Globalization;
using EfTurso.Client;

namespace EfTurso.Data.Tests;

/// <summary>
/// The vector functions of a SQLite file (#283). The expected values are what <c>sqld</c> 0.24.32 answers to the same SQL;
/// <c>TursoVectorParityTests</c> asks a server again.
/// </summary>
public sealed class SqliteVectorTests
{
    private static object? Scalar(string expression)
    {
        using var connection = new TursoSqliteDataSource("Data Source=:memory:").CreateConnection();
        connection.Open();
        using var command = new TursoCommand("SELECT " + expression, connection);
        return command.ExecuteScalar();
    }

    [Theory]
    [InlineData("vector32('[1,2.5,-3]')", "0000803F00002040000040C0")]
    [InlineData("vector('[1,2]')", "0000803F00000040")]
    [InlineData("vector32(' [ 1 , 2 ] ')", "0000803F00000040")]
    [InlineData("vector32('[1e3,+2,.5,1.]')", "00007A44000000400000003F0000803F")]
    [InlineData("vector32('[0.1,16777217,1e-46,3.4028236e38,1e39]')", "CDCCCC3D0000804B000000000000807F0000807F")]
    [InlineData("vector32(X'0000803F')", "0000803F")]
    [InlineData("vector32('[]')", "")]
    [InlineData("vector32(X'')", "")]
    public void A_text_becomes_the_bytes_of_libSQL(string expression, string bytes)
        => Assert.Equal(bytes, Convert.ToHexString(Assert.IsType<byte[]>(Scalar(expression))));

    [Theory]
    [InlineData("vector_extract(vector32('[1,2.5,-3]'))", "[1,2.5,-3]")]
    [InlineData("vector_extract('[1, 2]')", "[1,2]")]
    [InlineData("vector_extract(X'')", "[]")]
    [InlineData("vector_extract(X'0000C07F0000807F000080FF')", "[NaN,Inf,-Inf]")]
    [InlineData(
        "vector_extract(vector32('[0.1,1e10,1e-7,123456789,3.4028235e38,1.4e-45,-0.0,100000,1000000,0.3333333]'))",
        "[0.1,1e+10,1e-07,1.23457e+08,3.40282e+38,1.4013e-45,0,100000,1e+06,0.333333]")]
    public void The_bytes_become_the_text_of_libSQL(string expression, string text) => Assert.Equal(text, Scalar(expression));

    [Theory]
    [InlineData("vector_distance_cos('[1,0]','[0,1]')", 1.0)]
    [InlineData("vector_distance_cos('[1,2]','[1,2]')", 0.0)]
    [InlineData("vector_distance_cos(X'0000803F',X'00000040')", 0.0)]
    [InlineData("vector_distance_cos('[0.1,0.7,0.3]','[0.9,-0.2,0.45]')", 0.8921346664428711)]
    [InlineData("vector_distance_l2('[1,0]','[0,1]')", 1.4142135381698608)]
    [InlineData("vector_distance_l2('[0.1,0.7,0.3]','[0.9,-0.2,0.45]')", 1.2134660482406616)]
    [InlineData("vector_distance_l2('[16777217,1]','[0,0]')", 16777216.0)]
    [InlineData("vector_distance_l2('[]','[]')", 0.0)]
    [InlineData("vector_distance_l2('[1e30]','[-1e30]')", double.PositiveInfinity)]
    public void The_distances_are_those_of_libSQL(string expression, double distance)
        => Assert.Equal(distance, Assert.IsType<double>(Scalar(expression)), 1e-6);

    [Theory]
    [InlineData("vector_distance_cos('[0,0]','[1,2]')")]
    [InlineData("vector_distance_cos('[]','[]')")]
    [InlineData("vector_distance_cos('[1e20,1]','[1e20,1]')")]
    [InlineData("vector_distance_cos('[1e-30]','[1e-30]')")]
    public void A_vector_without_a_direction_has_no_cosine(string expression) => Assert.Equal(DBNull.Value, Scalar(expression));

    [Theory]
    [InlineData("vector32('')", "must start with '['")]
    [InlineData("vector32('1,2')", "must start with '['")]
    [InlineData("vector32('[1,2')", "must end with ']'")]
    [InlineData("vector32('[1,2] x')", "non-space symbols after closing ']' are forbidden")]
    [InlineData("vector32('[1,,2]')", "invalid float at position 1: ''")]
    [InlineData("vector32('[1,2,]')", "invalid float at position 2: ''")]
    [InlineData("vector32('[NaN]')", "invalid float at position 0: 'NaN'")]
    [InlineData("vector32('[inf]')", "invalid float at position 0: 'inf'")]
    [InlineData("vector32('[0x10]')", "invalid float at position 0: '0x10'")]
    [InlineData("vector32(NULL)", "got NULL, expected TEXT or BLOB")]
    [InlineData("vector32(1)", "got INTEGER, expected TEXT or BLOB")]
    [InlineData("vector_extract(1.5)", "got FLOAT, expected TEXT or BLOB")]
    [InlineData("vector_extract(X'000000')", "a BLOB of 3 bytes is not a vector of 32-bit numbers")]
    [InlineData("vector_distance_cos('[1]',NULL)", "got NULL, expected TEXT or BLOB")]
    [InlineData("vector_distance_cos('[1]','[1,2]')", "vectors must have the same length: 1 != 2")]
    [InlineData("vector_distance_l2('[1]','[1,2]')", "vectors must have the same length: 1 != 2")]
    [InlineData("vector32()", "wrong number of arguments")]
    [InlineData("vector64('[1]')", "A SQLite file only has vector, vector32, vector_extract")]
    public void What_is_not_a_vector_is_an_error(string expression, string message)
        => Assert.Contains(message, Assert.Throws<TursoException>(() => Scalar(expression)).Message, StringComparison.Ordinal);

    [Fact]
    public void The_language_of_the_computer_does_not_matter()
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("it-IT"); // a comma for the decimals
        try
        {
            Assert.Equal("[1.5,-0.25]", Scalar("vector_extract(vector32('[1.5,-0.25]'))"));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }
}
