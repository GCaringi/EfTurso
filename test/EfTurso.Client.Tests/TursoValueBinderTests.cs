using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using EfTurso.TestInfrastructure;

namespace EfTurso.Client.Tests;

/// <summary>
/// Parameter values must use the storage format of Microsoft.Data.Sqlite, which the inherited EF Core
/// Sqlite type mappings and SQL literals assume (#11).
/// </summary>
public class TursoValueBinderTests
{
    private enum Color : short { Red = 1, Green = 7 }

    private static JsonNode Written(object? value)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            TursoValueBinder.Bind(value).WriteTo(writer);
        }

        return JsonNode.Parse(stream.ToArray())!;
    }

    private static (string Type, string? Value) Bind(object? value)
    {
        var node = Written(value);
        var type = node["type"]!.GetValue<string>();
        var text = type switch
        {
            "null" => null,
            "blob" => node["base64"]!.GetValue<string>(),
            "float" => node["value"]!.GetValue<double>().ToString("R", CultureInfo.InvariantCulture),
            _ => node["value"]!.GetValue<string>()
        };
        return (type, text);
    }

    public static TheoryData<object?, string, string?> Cases => new()
    {
        { null, "null", null },
        { DBNull.Value, "null", null },
        { true, "integer", "1" },
        { false, "integer", "0" },
        { (byte)200, "integer", "200" },
        { (sbyte)-5, "integer", "-5" },
        { (short)-300, "integer", "-300" },
        { (ushort)65535, "integer", "65535" },
        { 42, "integer", "42" },
        { uint.MaxValue, "integer", "4294967295" },
        { long.MinValue, "integer", "-9223372036854775808" },
        { ulong.MaxValue, "integer", "-1" },
        { Color.Green, "integer", "7" },
        { 1.5d, "float", "1.5" },
        { 0.25f, "float", "0.25" },
        { (Half)1.5, "float", "1.5" },
        { Half.MaxValue, "float", "65504" },
        { Half.MinValue, "float", "-65504" },
        { double.NaN, "null", null },
        { double.PositiveInfinity, "null", null },
        { float.NegativeInfinity, "null", null },
        { Half.NaN, "null", null },
        { Half.PositiveInfinity, "null", null },
        { Half.NegativeInfinity, "null", null },
        { 12.3400m, "text", "12.34" },
        { 10m, "text", "10.0" },
        { 10.00m, "text", "10.0" },
        { 0m, "text", "0.0" },
        { decimal.MinValue, "text", "-79228162514264337593543950335.0" },
        { 0.0000000000000000000000000001m, "text", "0.0000000000000000000000000001" },
        { 1.2345678901234567890123456789m, "text", "1.2345678901234567890123456789" },
        { -0.00m, "text", "0.0" },
        { -0.5m, "text", "-0.5" },
        { "hello", "text", "hello" },
        { 'x', "text", "x" },
        { new Guid("0a1b2c3d-4e5f-6789-abcd-ef0123456789"), "text", "0A1B2C3D-4E5F-6789-ABCD-EF0123456789" },
        { new DateTime(2024, 3, 9, 14, 5, 7, DateTimeKind.Utc).AddTicks(1234567), "text", "2024-03-09 14:05:07.1234567" },
        { new DateTime(2024, 3, 9, 14, 5, 7), "text", "2024-03-09 14:05:07" },
        { new DateTimeOffset(2024, 3, 9, 14, 5, 7, TimeSpan.FromHours(2)), "text", "2024-03-09 14:05:07+02:00" },
        { new DateOnly(2024, 3, 9), "text", "2024-03-09" },
        { new TimeOnly(14, 5, 7), "text", "14:05:07.0000000" },
        { new TimeOnly(14, 5, 7).Add(TimeSpan.FromTicks(1234567)), "text", "14:05:07.1234567" },
        { new TimeSpan(1, 2, 3, 4), "text", "1.02:03:04" },
        { new byte[] { 1, 2, 3 }, "blob", "AQID" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Bind_uses_the_Microsoft_Data_Sqlite_format(object? value, string expectedType, string? expectedValue)
        => Assert.Equal((expectedType, expectedValue), Bind(value));

    [Fact]
    public void Bind_rejects_unsupported_types_instead_of_calling_ToString()
    {
        var ex = Assert.Throws<NotSupportedException>(() => TursoValueBinder.Bind(new Uri("http://localhost")));
        Assert.Contains("System.Uri", ex.Message, StringComparison.Ordinal);
        Assert.Throws<NotSupportedException>(() => TursoValueBinder.Bind(new object()));
    }

    // There are only 65536 values of Half, so all of them are checked: a double holds each finite one exactly.
    [Fact]
    public void Every_finite_Half_survives_the_conversion_to_REAL_and_back()
    {
        for (var bits = 0; bits <= ushort.MaxValue; bits++)
        {
            var value = BitConverter.UInt16BitsToHalf((ushort)bits);
            if (!Half.IsFinite(value))
            {
                continue;
            }

            var sent = Written(value)["value"]!.GetValue<double>();
            using var reader = new TursoDataReader(["h"], ["REAL"], new IReadOnlyList<object?>[] { new object?[] { sent } });
            Assert.True(reader.Read());
            Assert.Equal((ushort)bits, BitConverter.HalfToUInt16Bits(reader.GetFieldValue<Half>(0)));
        }
    }

    // -- Round trip against the selected target (local sqld by default) ------------------------------

    public static TheoryData<object, string> RoundTripCases => new()
    {
        { new Guid("0a1b2c3d-4e5f-6789-abcd-ef0123456789"), "'0A1B2C3D-4E5F-6789-ABCD-EF0123456789'" },
        { new DateOnly(2024, 3, 9), "'2024-03-09'" },
        { new TimeOnly(14, 5, 7), "'14:05:07.0000000'" },
        { new DateTime(2024, 3, 9, 14, 5, 7), "'2024-03-09 14:05:07'" },
        { 12.34m, "'12.34'" },
        { uint.MaxValue, "4294967295" },
        { (ushort)65535, "65535" },
        { (sbyte)-5, "-5" },
    };

    [TursoTheory]
    [MemberData(nameof(RoundTripCases))]
    public void A_parameter_equals_the_EF_Core_literal_of_the_same_value(object value, string literal)
    {
        using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT @p = {literal}, typeof(@p)";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@p";
        parameter.Value = value;
        command.Parameters.Add(parameter);

        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(1L, reader.GetInt64(0));
        Assert.Equal(literal.StartsWith('\'') ? "text" : "integer", reader.GetString(1));
    }

    [TursoFact]
    public void Half_values_round_trip_through_a_REAL_column()
    {
        Half[] values = [Half.MinValue, (Half)(-0.1), Half.Zero, Half.Epsilon, (Half)0.1, Half.One, Half.MaxValue];
        using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        connection.Open();
        foreach (var value in values)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT CAST(@p AS REAL), typeof(@p), NULL";
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@p";
            parameter.Value = value;
            command.Parameters.Add(parameter);

            using var reader = command.ExecuteReader();
            Assert.True(reader.Read());
            Assert.Equal(value, reader.GetFieldValue<Half>(0));
            Assert.Equal(value, reader.GetFieldValue<Half?>(0));
            Assert.Equal("real", reader.GetString(1));
            Assert.Null(reader.GetFieldValue<Half?>(2));
        }
    }

    [TursoFact]
    public void Non_finite_doubles_are_stored_as_NULL()
    {
        using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT @p IS NULL";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@p";
        parameter.Value = double.NaN;
        command.Parameters.Add(parameter);

        Assert.Equal(1L, Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture));
    }
}
