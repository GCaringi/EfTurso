using System.Data;
using System.Data.Common;
using System.Globalization;
using EfTurso.TestInfrastructure;

namespace EfTurso.Client.Tests;

/// <summary>The <see cref="DbDataReader" /> contract points of <see cref="TursoDataReader" /> (#21).</summary>
public class TursoDataReaderContractTests
{
    private static TursoDataReader Reader(string[] columns, params object?[][] rows)
        => new(columns, null, rows.Select(r => (IReadOnlyList<object?>)r).ToArray());

    // ---- closed state versus end of data

    [Fact]
    public void IsClosed_is_false_at_the_end_of_the_data_and_true_after_Close()
    {
        var reader = Reader(["a"], [1L]);

        Assert.True(reader.Read());
        Assert.False(reader.Read());
        Assert.False(reader.IsClosed);

        reader.Close();
        Assert.True(reader.IsClosed);
        reader.Close(); // closing twice is fine
    }

    [Fact]
    public void Dispose_closes_the_reader()
    {
        var reader = Reader(["a"], [1L]);
        reader.Dispose();
        Assert.True(reader.IsClosed);
    }

    [Fact]
    public void Read_and_value_access_on_a_closed_reader_throw_InvalidOperationException()
    {
        var reader = Reader(["a"], [1L]);
        reader.Read();
        reader.Close();

        Assert.Throws<InvalidOperationException>(() => reader.Read());
        Assert.Throws<InvalidOperationException>(() => reader.GetValue(0));
    }

    // ---- no current row

    [Fact]
    public void Reading_a_value_without_a_current_row_throws_InvalidOperationException()
    {
        var reader = Reader(["a"], [1L]);

        Assert.Throws<InvalidOperationException>(() => reader.GetInt64(0));   // before Read()
        Assert.Throws<InvalidOperationException>(() => reader.GetValues(new object[1]));
        Assert.Throws<InvalidOperationException>(() => reader.IsDBNull(0));

        reader.Read();
        Assert.Equal(1L, reader.GetInt64(0));

        reader.Read(); // past the last row
        Assert.Throws<InvalidOperationException>(() => reader.GetInt64(0));
    }

    [Fact]
    public void A_bad_ordinal_throws_IndexOutOfRangeException()
    {
        var reader = Reader(["a"], [1L]);
        reader.Read();

        Assert.Throws<IndexOutOfRangeException>(() => reader.GetValue(5));
        Assert.Throws<IndexOutOfRangeException>(() => reader.GetValue(-1));
    }

    [Fact]
    public void Read_keeps_returning_false_after_the_end()
    {
        var reader = Reader(["a"]);

        Assert.False(reader.Read());
        Assert.False(reader.Read());
        Assert.False(reader.Read());
    }

    // ---- enumerator

    [Fact]
    public void GetEnumerator_enumerates_records_not_column_values()
    {
        var reader = Reader(["a", "b"], [1L, "x"], [2L, "y"]);

        var rows = new List<(object A, object B)>();
        foreach (DbDataRecord record in reader)
        {
            rows.Add((record[0], record[1]));
        }

        Assert.Equal([((object)1L, (object)"x"), ((object)2L, (object)"y")], rows);
    }

    // ---- GetString

    [Fact]
    public void GetString_converts_numbers_with_the_invariant_culture()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("it-IT");
        try
        {
            var reader = Reader(["i", "d", "s"], [42L, 1.5, "text"]);
            reader.Read();

            Assert.Equal("42", reader.GetString(0));
            Assert.Equal("1.5", reader.GetString(1));
            Assert.Equal("text", reader.GetString(2));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void GetString_rejects_NULL_and_BLOB()
    {
        var reader = Reader(["n", "b"], [DBNull.Value, new byte[] { 1 }]);
        reader.Read();

        Assert.Throws<InvalidCastException>(() => reader.GetString(0));
        Assert.Throws<InvalidCastException>(() => reader.GetString(1));
    }

    // ---- GetBytes / GetChars

    [Fact]
    public void GetBytes_returns_the_length_without_a_buffer_and_copies_ranges_with_one()
    {
        var reader = Reader(["b"], [new byte[] { 1, 2, 3, 4, 5 }]);
        reader.Read();

        Assert.Equal(5, reader.GetBytes(0, 0, null, 0, 0));

        var buffer = new byte[4];
        Assert.Equal(3, reader.GetBytes(0, 2, buffer, 1, 3));
        Assert.Equal(new byte[] { 0, 3, 4, 5 }, buffer);

        Assert.Equal(2, reader.GetBytes(0, 3, buffer, 0, 4)); // clipped at the end of the value
        Assert.Equal(0, reader.GetBytes(0, 5, buffer, 0, 4)); // offset at the end: nothing left
    }

    [Fact]
    public void GetBytes_validates_its_arguments_and_the_column_type()
    {
        var reader = Reader(["b", "t"], [new byte[] { 1, 2 }, "text"]);
        reader.Read();

        var buffer = new byte[2];
        Assert.Throws<ArgumentOutOfRangeException>(() => reader.GetBytes(0, -1, buffer, 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => reader.GetBytes(0, 0, buffer, 3, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => reader.GetBytes(0, 0, buffer, 1, 5));
        Assert.Throws<InvalidCastException>(() => reader.GetBytes(1, 0, buffer, 0, 1));
    }

    [Fact]
    public void GetChars_returns_the_length_without_a_buffer_and_copies_ranges_with_one()
    {
        var reader = Reader(["t"], ["hello"]);
        reader.Read();

        Assert.Equal(5, reader.GetChars(0, 0, null, 0, 0));

        var buffer = new char[3];
        Assert.Equal(3, reader.GetChars(0, 1, buffer, 0, 3));
        Assert.Equal("ell", new string(buffer));
        Assert.Equal(0, reader.GetChars(0, 9, buffer, 0, 3));
    }

    // ---- dates

    [Fact]
    public void GetDateTime_accepts_text_and_a_Julian_day_like_the_other_date_methods()
    {
        // Julian day 2459580.5 is 2022-01-01 00:00 UTC; a whole day number falls at noon.
        var reader = Reader(
            ["text", "real", "int"],
            ["2022-01-01 00:00:00", 2459580.5, 2459581L]);
        reader.Read();

        Assert.Equal(new DateTime(2022, 1, 1), reader.GetDateTime(0));
        Assert.Equal(new DateTime(2022, 1, 1), reader.GetDateTime(1));
        Assert.Equal(new DateTime(2022, 1, 1, 12, 0, 0), reader.GetDateTime(2));
        Assert.Equal(new DateTime(2022, 1, 1), reader.GetFieldValue<DateTimeOffset>(1).DateTime);
        Assert.Equal(new DateOnly(2022, 1, 1), reader.GetFieldValue<DateOnly>(1));
    }

    [Fact]
    public void GetTimeSpan_reads_a_number_as_days()
    {
        var reader = Reader(["d"], [1.5]);
        reader.Read();

        Assert.Equal(TimeSpan.FromHours(36), reader.GetFieldValue<TimeSpan>(0));
    }

    [Fact]
    public void Half_is_read_from_REAL_and_INTEGER_values_and_from_NULL_only_when_nullable()
    {
        var reader = Reader(["real", "integer", "null"], [0.5, 2L, null]);
        reader.Read();

        Assert.Equal((Half)0.5, reader.GetFieldValue<Half>(0));
        Assert.Equal((Half)0.5, reader.GetFieldValue<Half?>(0));
        Assert.Equal((Half)2, reader.GetFieldValue<Half>(1));
        Assert.Null(reader.GetFieldValue<Half?>(2));
        Assert.Throws<InvalidCastException>(() => reader.GetFieldValue<Half>(2));
    }

    // ---- GetOrdinal

    [Fact]
    public void GetOrdinal_is_case_insensitive_and_unknown_names_throw_IndexOutOfRangeException()
    {
        var reader = Reader(["Id", "Name", "id"], [1L, "x", 2L]);

        Assert.Equal(0, reader.GetOrdinal("id")); // first column wins on a duplicate
        Assert.Equal(1, reader.GetOrdinal("NAME"));
        Assert.Throws<IndexOutOfRangeException>(() => reader.GetOrdinal("missing"));
        Assert.Throws<ArgumentNullException>(() => reader.GetOrdinal(null!));
    }

    [Fact]
    public void IsDBNull_distinguishes_NULL_from_values()
    {
        var reader = Reader(["a", "b"], [null, 1L]);
        reader.Read();

        Assert.True(reader.IsDBNull(0));
        Assert.False(reader.IsDBNull(1));
    }

    // ---- constructor surface

    [Fact]
    public void The_reader_has_no_public_constructor()
        => Assert.Empty(typeof(TursoDataReader).GetConstructors());

    // ---- CommandBehavior.CloseConnection (against sqld)

    [TursoFact]
    public void CloseConnection_behavior_closes_the_connection_with_the_reader()
    {
        using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        connection.Open();

        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT 1";
            using var reader = command.ExecuteReader(CommandBehavior.CloseConnection);
            Assert.True(reader.Read());
            Assert.Equal(ConnectionState.Open, connection.State);
        }

        Assert.Equal(ConnectionState.Closed, connection.State);
    }

    [TursoFact]
    public void Default_behavior_leaves_the_connection_open()
    {
        using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        connection.Open();

        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT 1";
            using var reader = command.ExecuteReader();
            reader.Read();
        }

        Assert.Equal(ConnectionState.Open, connection.State);
    }
}
