using System.Globalization;

namespace EfTurso.Client.Tests;

/// <summary>
/// Decimals read from a REAL value keep 15 significant digits on every .NET version (#163). .NET 11 no longer rounds
/// when it converts a double to decimal, so the first test is the one that fails there without the fix; on .NET 10 it
/// pins the behavior. <see cref="RealToDecimal.Round15" /> is tested directly because .NET 10 never calls it.
/// </summary>
public class TursoDataReaderDecimalTests
{
    // Values a double cannot hold exactly, except 1.5, and the decimal they must give.
    public static TheoryData<double, string> Reals => new()
    {
        { 1.23, "1.23" },
        { -1.23, "-1.23" },
        { 0.1, "0.1" },
        { 0.1 + 0.2, "0.3" },
        { 19.99, "19.99" },
        { 1.5, "1.5" },
        { 1.0 / 3, "0.333333333333333" },
        { 123456789012.34, "123456789012.34" },
        { 0.00001, "0.00001" },
        { 1e20, "100000000000000000000" },
        { 0, "0" },
    };

    private static TursoDataReader ReaderOn(object value)
    {
        var reader = new TursoDataReader(["v"], null, [(IReadOnlyList<object?>)[value]]);
        Assert.True(reader.Read());
        return reader;
    }

    [Theory]
    [MemberData(nameof(Reals))]
    public void A_decimal_read_from_a_real_keeps_15_digits(double real, string expected)
    {
        using var reader = ReaderOn(real);

        Assert.Equal(expected, reader.GetDecimal(0).ToString(CultureInfo.InvariantCulture));
        Assert.Equal(expected, reader.GetFieldValue<decimal>(0).ToString(CultureInfo.InvariantCulture));
        Assert.Equal(expected, reader.GetFieldValue<decimal?>(0)?.ToString(CultureInfo.InvariantCulture));
    }

    [Theory]
    [MemberData(nameof(Reals))]
    public void Round15_gives_the_same_decimals(double real, string expected)
        => Assert.Equal(expected, RealToDecimal.Round15(real).ToString(CultureInfo.InvariantCulture));

    [Theory]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NaN)]
    [InlineData(1e29)]
    public void A_real_that_does_not_fit_throws_OverflowException(double real)
    {
        using var reader = ReaderOn(real);

        Assert.Throws<OverflowException>(() => reader.GetDecimal(0));
    }

    [Fact]
    public void Round15_throws_OverflowException_when_the_value_does_not_fit()
        => Assert.Throws<OverflowException>(() => RealToDecimal.Round15(1e29));

    [Fact]
    public void A_decimal_stored_as_text_is_read_with_all_its_digits()
    {
        using var reader = ReaderOn("1234567890.123456789012345678");

        Assert.Equal(1234567890.123456789012345678m, reader.GetDecimal(0));
    }

    [Fact]
    public void A_decimal_read_from_an_integer_is_exact()
    {
        using var reader = ReaderOn(long.MaxValue);

        Assert.Equal(9223372036854775807m, reader.GetDecimal(0));
    }
}
