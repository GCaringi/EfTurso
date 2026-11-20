using System.Collections;
using System.Data.Common;
using System.Globalization;

namespace EfTurso.Data;

/// <summary>
/// <see cref="DbDataReader"/> implementation for Turso/libSQL query results.
/// </summary>
public sealed class TursoDataReader : DbDataReader
{
    private readonly IReadOnlyList<string> _columns;
    private readonly IReadOnlyList<string?> _declaredTypes;
    private readonly IReadOnlyList<IReadOnlyList<object?>> _rows;
    private int _position = -1;

    public TursoDataReader()
    {
        _columns = Array.Empty<string>();
        _declaredTypes = Array.Empty<string?>();
        _rows = Array.Empty<IReadOnlyList<object?>>();
    }

    internal TursoDataReader(
        IReadOnlyList<string> columns,
        IReadOnlyList<string?>? declaredTypes,
        IReadOnlyList<IReadOnlyList<object?>> rows)
    {
        _columns = columns;
        _declaredTypes = declaredTypes ?? Array.Empty<string?>();
        _rows = rows;
    }

    public override int FieldCount => _columns.Count;

    public override object this[string name] => this[GetOrdinal(name)];
    public override object this[int ordinal] => _rows[_position][ordinal] ?? DBNull.Value;

    public override int Depth => 0;
    public override bool HasRows => _rows.Count > 0;
    public override bool IsClosed => _position >= _rows.Count;
    public override int RecordsAffected => -1;
    public override int VisibleFieldCount => FieldCount;

    public override bool GetBoolean(int ordinal) => Convert.ToBoolean(this[ordinal], CultureInfo.InvariantCulture);
    public override byte GetByte(int ordinal) => Convert.ToByte(this[ordinal], CultureInfo.InvariantCulture);
    public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length)
        => throw new NotSupportedException();

    public override char GetChar(int ordinal) => Convert.ToChar(this[ordinal], CultureInfo.InvariantCulture);
    public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length)
        => throw new NotSupportedException();

    public override string GetDataTypeName(int ordinal)
        => _declaredTypes.Count > ordinal && _declaredTypes[ordinal] is { } declaredType
            ? declaredType
            : GetFieldType(ordinal).Name;

    public override DateTime GetDateTime(int ordinal) => DateTime.Parse(
        Convert.ToString(this[ordinal], CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture,
        DateTimeStyles.RoundtripKind);
    public override decimal GetDecimal(int ordinal) => Convert.ToDecimal(this[ordinal], CultureInfo.InvariantCulture);
    public override double GetDouble(int ordinal) => Convert.ToDouble(this[ordinal], CultureInfo.InvariantCulture);

    public override IEnumerator GetEnumerator() => _rows[_position].GetEnumerator();

    public override Type GetFieldType(int ordinal)
    {
        var declaredType = _declaredTypes.Count > ordinal ? _declaredTypes[ordinal] : null;
        switch (declaredType)
        {
            // The four SQLite storage classes are the only declared types guaranteed to match the
            // runtime value type (mirrors Microsoft.Data.Sqlite). DATETIME/BOOLEAN/NUMERIC/... are
            // stored as TEXT/INTEGER/REAL and fall through to value-based inference.
            case "INTEGER":
                return typeof(long);
            case "REAL":
                return typeof(double);
            case "TEXT":
                return typeof(string);
            case "BLOB":
                return typeof(byte[]);
        }

        // EF Core's buffered reader (used when a retrying execution strategy is configured) calls
        // GetFieldType/GetDataTypeName BEFORE any row is read (position == -1), so the type must
        // never come from the current row. Infer from the first row's value instead; with no rows
        // (or a null first value) the type is unknowable, so report object.
        return _rows.Count > 0
            && _rows[0].Count > ordinal
            && _rows[0][ordinal] is { } firstValue
                ? firstValue.GetType()
                : typeof(object);
    }

    public override float GetFloat(int ordinal) => Convert.ToSingle(this[ordinal], CultureInfo.InvariantCulture);
    public override Guid GetGuid(int ordinal) => Guid.Parse(
        Convert.ToString(this[ordinal], CultureInfo.InvariantCulture)!);
    public override short GetInt16(int ordinal) => Convert.ToInt16(this[ordinal], CultureInfo.InvariantCulture);
    public override int GetInt32(int ordinal) => Convert.ToInt32(this[ordinal], CultureInfo.InvariantCulture);
    public override long GetInt64(int ordinal) => Convert.ToInt64(this[ordinal], CultureInfo.InvariantCulture);
    public override string GetName(int ordinal) => _columns[ordinal];

    public override int GetOrdinal(string name)
    {
        for (var i = 0; i < _columns.Count; i++)
        {
            if (string.Equals(_columns[i], name, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }
        // DbDataReader.GetOrdinal is documented to throw IndexOutOfRangeException for an unknown column.
#pragma warning disable CA2201
        throw new IndexOutOfRangeException($"No column named '{name}'.");
#pragma warning restore CA2201
    }

    public override string GetString(int ordinal) => (string)this[ordinal];
    public override object GetValue(int ordinal) => this[ordinal];

    /// <summary>
    /// Reads the column value converted to <typeparamref name="T"/>, mirroring
    /// <c>Microsoft.Data.Sqlite.SqliteValueReader.GetFieldValue</c>. libSQL/Hrana returns integers
    /// as <see cref="long"/>, floats as <see cref="double"/>, text as <see cref="string"/> and
    /// blobs as <c>byte[]</c>; EF's materializer asks for the CLR type of the property (e.g.
    /// <c>uint</c>, <c>ushort</c>), so the reader must convert rather than rely on the base class's
    /// hard cast (which throws for <c>Int64 → UInt32</c>).
    /// </summary>
    public override T GetFieldValue<T>(int ordinal)
    {
        // Fast paths for the common CLR types; the JIT recognizes these and elides the rest.
        if (typeof(T) == typeof(bool))
        {
            return (T)(object)GetBoolean(ordinal);
        }

        if (typeof(T) == typeof(byte))
        {
            return (T)(object)GetByte(ordinal);
        }

        if (typeof(T) == typeof(char))
        {
            return (T)(object)GetChar(ordinal);
        }

        if (typeof(T) == typeof(DateTime))
        {
            return (T)(object)GetDateTime(ordinal);
        }

        if (typeof(T) == typeof(DateTimeOffset))
        {
            return (T)(object)GetDateTimeOffset(ordinal);
        }

        if (typeof(T) == typeof(DateOnly))
        {
            return (T)(object)GetDateOnly(ordinal);
        }

        if (typeof(T) == typeof(TimeOnly))
        {
            return (T)(object)GetTimeOnly(ordinal);
        }

        if (typeof(T) == typeof(decimal))
        {
            return (T)(object)GetDecimal(ordinal);
        }

        if (typeof(T) == typeof(double))
        {
            return (T)(object)GetDouble(ordinal);
        }

        if (typeof(T) == typeof(float))
        {
            return (T)(object)GetFloat(ordinal);
        }

        if (typeof(T) == typeof(Guid))
        {
            return (T)(object)GetGuid(ordinal);
        }

        if (typeof(T) == typeof(int))
        {
            return (T)(object)GetInt32(ordinal);
        }

        if (typeof(T) == typeof(long))
        {
            return (T)(object)GetInt64(ordinal);
        }

        if (typeof(T) == typeof(sbyte))
        {
            return (T)(object)checked((sbyte)GetInt64(ordinal));
        }

        if (typeof(T) == typeof(short))
        {
            return (T)(object)GetInt16(ordinal);
        }

        if (typeof(T) == typeof(TimeSpan))
        {
            return (T)(object)GetTimeSpan(ordinal);
        }

        if (typeof(T) == typeof(uint))
        {
            return (T)(object)checked((uint)GetInt64(ordinal));
        }

        if (typeof(T) == typeof(ulong))
        {
            return (T)(object)(ulong)GetInt64(ordinal);
        }

        if (typeof(T) == typeof(ushort))
        {
            return (T)(object)checked((ushort)GetInt64(ordinal));
        }

        // Slow path: nulls, nullable<T>, enums and anything else.
        if (IsDBNull(ordinal))
        {
            return default(T) is null
                ? default!
                : throw new InvalidCastException($"Cannot read a null value for column '{GetName(ordinal)}' as '{typeof(T)}'.");
        }

        if (typeof(T) == typeof(string))
        {
            return (T)(object)GetString(ordinal);
        }

        var type = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        if (type.IsEnum)
        {
            type = Enum.GetUnderlyingType(type);
        }

        if (type == typeof(bool))
        {
            return (T)(object)GetBoolean(ordinal);
        }

        if (type == typeof(byte))
        {
            return (T)(object)GetByte(ordinal);
        }

        if (type == typeof(byte[]))
        {
            return (T)(object)GetBlob(ordinal);
        }

        if (type == typeof(char))
        {
            return (T)(object)GetChar(ordinal);
        }

        if (type == typeof(DateTime))
        {
            return (T)(object)GetDateTime(ordinal);
        }

        if (type == typeof(DateTimeOffset))
        {
            return (T)(object)GetDateTimeOffset(ordinal);
        }

        if (type == typeof(DateOnly))
        {
            return (T)(object)GetDateOnly(ordinal);
        }

        if (type == typeof(TimeOnly))
        {
            return (T)(object)GetTimeOnly(ordinal);
        }

        if (type == typeof(decimal))
        {
            return (T)(object)GetDecimal(ordinal);
        }

        if (type == typeof(double))
        {
            return (T)(object)GetDouble(ordinal);
        }

        if (type == typeof(float))
        {
            return (T)(object)GetFloat(ordinal);
        }

        if (type == typeof(Guid))
        {
            return (T)(object)GetGuid(ordinal);
        }

        if (type == typeof(int))
        {
            return (T)(object)GetInt32(ordinal);
        }

        if (type == typeof(long))
        {
            return (T)(object)GetInt64(ordinal);
        }

        if (type == typeof(sbyte))
        {
            return (T)(object)checked((sbyte)GetInt64(ordinal));
        }

        if (type == typeof(short))
        {
            return (T)(object)GetInt16(ordinal);
        }

        if (type == typeof(TimeSpan))
        {
            return (T)(object)GetTimeSpan(ordinal);
        }

        if (type == typeof(uint))
        {
            return (T)(object)checked((uint)GetInt64(ordinal));
        }

        if (type == typeof(ulong))
        {
            return (T)(object)(ulong)GetInt64(ordinal);
        }

        if (type == typeof(ushort))
        {
            return (T)(object)checked((ushort)GetInt64(ordinal));
        }

        return (T)this[ordinal];
    }

    private DateTimeOffset GetDateTimeOffset(int ordinal)
    {
        var value = this[ordinal];
        return value switch
        {
            long ticks => new DateTimeOffset(FromJulianDate(ticks), TimeSpan.Zero),
            double julian => new DateTimeOffset(FromJulianDate(julian), TimeSpan.Zero),
            _ => DateTimeOffset.Parse(
                Convert.ToString(value, CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal),
        };
    }

    private DateOnly GetDateOnly(int ordinal)
    {
        var value = this[ordinal];
        return value switch
        {
            long ticks => DateOnly.FromDateTime(FromJulianDate(ticks)),
            double julian => DateOnly.FromDateTime(FromJulianDate(julian)),
            _ => DateOnly.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture),
        };
    }

    private TimeOnly GetTimeOnly(int ordinal)
        => TimeOnly.Parse(Convert.ToString(this[ordinal], CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture);

    private TimeSpan GetTimeSpan(int ordinal)
    {
        var value = this[ordinal];
        return value switch
        {
            long ticks => TimeSpan.FromDays(ticks),
            double days => TimeSpan.FromDays(days),
            _ => TimeSpan.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture),
        };
    }

    private byte[] GetBlob(int ordinal)
        => (byte[])this[ordinal];

    private static DateTime FromJulianDate(double julianDate)
    {
        // Same algorithm as Microsoft.Data.Sqlite (from SQLite's date.c).
        var iJD = (long)(julianDate * 86400000.0 + 0.5);
        var Z = (int)((iJD + 43200000) / 86400000);
        var A = (int)((Z - 1867216.25) / 36524.25);
        A = Z + 1 + A - (A / 4);
        var B = A + 1524;
        var C = (int)((B - 122.1) / 365.25);
        var D = (36525 * (C & 32767)) / 100;
        var E = (int)((B - D) / 30.6001);
        var X1 = (int)(30.6001 * E);
        var day = B - D - X1;
        var month = E < 14 ? E - 1 : E - 13;
        var year = month > 2 ? C - 4716 : C - 4715;

        var s = (int)((iJD + 43200000) % 86400000);
        var fracSecond = s / 1000.0;
        s = (int)fracSecond;
        fracSecond -= s;
        var hour = s / 3600;
        s -= hour * 3600;
        var minute = s / 60;
        fracSecond += s - minute * 60;

        var second = (int)fracSecond;
        var millisecond = (int)Math.Round((fracSecond - second) * 1000.0);

        return new DateTime(year, month, day, hour, minute, second, millisecond);
    }

    public override int GetValues(object[] values)
    {
        var row = _rows[_position];
        var count = Math.Min(values.Length, row.Count);
        for (var i = 0; i < count; i++)
        {
            values[i] = row[i] ?? DBNull.Value;
        }
        return count;
    }

    public override bool IsDBNull(int ordinal) => this[ordinal] == DBNull.Value;

    public override bool NextResult() => false;

    public override bool Read()
    {
        _position++;
        return _position < _rows.Count;
    }
}
