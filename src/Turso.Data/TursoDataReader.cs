using System.Collections;
using System.Data.Common;
using System.Globalization;

namespace Turso.Data;

/// <summary>
/// <see cref="DbDataReader"/> implementation for Turso/libSQL query results.
/// </summary>
public sealed class TursoDataReader : DbDataReader
{
    private readonly IReadOnlyList<string> _columns;
    private readonly IReadOnlyList<IReadOnlyList<object?>> _rows;
    private int _position = -1;

    public TursoDataReader()
    {
        _columns = Array.Empty<string>();
        _rows = Array.Empty<IReadOnlyList<object?>>();
    }

    internal TursoDataReader(IReadOnlyList<string> columns, IReadOnlyList<IReadOnlyList<object?>> rows)
    {
        _columns = columns;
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

    public override string GetDataTypeName(int ordinal) => GetFieldType(ordinal).Name;

    public override DateTime GetDateTime(int ordinal) => DateTime.Parse(
        Convert.ToString(this[ordinal], CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture,
        DateTimeStyles.RoundtripKind);
    public override decimal GetDecimal(int ordinal) => Convert.ToDecimal(this[ordinal], CultureInfo.InvariantCulture);
    public override double GetDouble(int ordinal) => Convert.ToDouble(this[ordinal], CultureInfo.InvariantCulture);

    public override IEnumerator GetEnumerator() => _rows[_position].GetEnumerator();

    public override Type GetFieldType(int ordinal) => this[ordinal].GetType();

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
        throw new IndexOutOfRangeException($"No column named '{name}'.");
    }

    public override string GetString(int ordinal) => (string)this[ordinal];
    public override object GetValue(int ordinal) => this[ordinal];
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
