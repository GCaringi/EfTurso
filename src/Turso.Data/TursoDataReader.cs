using System.Collections;
using System.Data.Common;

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

    public override bool GetBoolean(int ordinal) => (bool)this[ordinal];
    public override byte GetByte(int ordinal) => (byte)this[ordinal];
    public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length)
        => throw new NotSupportedException();

    public override char GetChar(int ordinal) => (char)this[ordinal];
    public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length)
        => throw new NotSupportedException();

    public override string GetDataTypeName(int ordinal) => GetFieldType(ordinal).Name;

    public override DateTime GetDateTime(int ordinal) => (DateTime)this[ordinal];
    public override decimal GetDecimal(int ordinal) => (decimal)this[ordinal];
    public override double GetDouble(int ordinal) => (double)this[ordinal];

    public override IEnumerator GetEnumerator() => _rows[_position].GetEnumerator();

    public override Type GetFieldType(int ordinal) => this[ordinal].GetType();

    public override float GetFloat(int ordinal) => (float)this[ordinal];
    public override Guid GetGuid(int ordinal) => (Guid)this[ordinal];
    public override short GetInt16(int ordinal) => (short)this[ordinal];
    public override int GetInt32(int ordinal) => (int)this[ordinal];
    public override long GetInt64(int ordinal) => (long)this[ordinal];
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
