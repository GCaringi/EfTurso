using System.Collections;
using System.Collections.ObjectModel;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace EfTurso.Client;

/// <summary>
/// <see cref="DbDataReader"/> implementation for Turso/libSQL query results.
/// </summary>
public sealed class TursoDataReader : DbDataReader, IDbColumnSchemaGenerator
{
    // The result sets of the batch (one for a plain command); the fields below describe the current one.
    private readonly IReadOnlyList<ReaderResultSet> _resultSets;
    private readonly int _recordsAffected;
    private int _resultSetIndex;
    private IReadOnlyList<string> _columns;
    private IReadOnlyList<string?> _declaredTypes;
    private IReadOnlyList<IReadOnlyList<object?>> _rows;
    private readonly DbConnection? _connectionToClose;
    private Dictionary<string, int>? _ordinals;
    private int _position = -1;
    private bool _closed;
    private readonly HranaCursor? _cursor; // only with Streaming=true
    private bool _cursorOnRow;

    internal TursoDataReader(
        IReadOnlyList<string> columns,
        IReadOnlyList<string?>? declaredTypes,
        IReadOnlyList<IReadOnlyList<object?>> rows,
        DbConnection? connectionToClose = null)
        : this([new ReaderResultSet(columns, declaredTypes, rows)], -1, connectionToClose)
    {
    }

    /// <summary>A reader over several result sets (a batch); <c>NextResult()</c> moves from one to the next.</summary>
    internal TursoDataReader(
        IReadOnlyList<ReaderResultSet> resultSets,
        int recordsAffected,
        DbConnection? connectionToClose = null)
    {
        ArgumentOutOfRangeException.ThrowIfZero(resultSets.Count);
        _resultSets = resultSets;
        _recordsAffected = recordsAffected;
        _connectionToClose = connectionToClose;
        (_columns, _declaredTypes, _rows) = Describe(resultSets[0]);
    }

    /// <summary>
    /// A reader that takes the rows from the server while they are read. The first one has been read already, because
    /// <see cref="HasRows"/> and <see cref="GetFieldType"/> need it: it is the only one in the result set.
    /// </summary>
    internal TursoDataReader(HranaCursor cursor, bool hasRow, DbConnection? connectionToClose)
        : this([new ReaderResultSet(cursor.Columns, cursor.DeclaredTypes, hasRow ? [cursor.Row] : [])], -1, connectionToClose)
        => _cursor = cursor;

    /// <summary>
    /// The answer to a command with <see cref="TursoCommand.RowChecks"/> when a statement did not change one row: nothing
    /// was saved, and there is nothing to read.
    /// </summary>
    internal static TursoDataReader ForFailedRowCheck() => new([], null, []) { RowCheckFailed = true };

    /// <summary>See <see cref="ForFailedRowCheck"/>.</summary>
    internal bool RowCheckFailed { get; private init; }

    private static (IReadOnlyList<string>, IReadOnlyList<string?>, IReadOnlyList<IReadOnlyList<object?>>) Describe(ReaderResultSet set)
        => (set.Columns, set.DeclaredTypes ?? Array.Empty<string?>(), set.Rows);

    public override int FieldCount => _columns.Count;

    public override object this[string name] => this[GetOrdinal(name)];

    public override object this[int ordinal]
    {
        get
        {
            var row = CurrentRow();
            // DbDataReader documents IndexOutOfRangeException for a bad ordinal.
#pragma warning disable CA2201
            return (uint)ordinal < (uint)row.Count
                ? row[ordinal] ?? DBNull.Value
                : throw new IndexOutOfRangeException($"The column ordinal {ordinal} is out of range (0 to {row.Count - 1}).");
#pragma warning restore CA2201
        }
    }

    public override int Depth => 0;
    public override bool HasRows => _rows.Count > 0;

    /// <summary>True once <see cref="Close" /> or <c>Dispose</c> was called, not when the last row was read.</summary>
    public override bool IsClosed => _closed;
    public override int RecordsAffected => _recordsAffected;
    public override int VisibleFieldCount => FieldCount;

    /// <summary>
    /// Closes the reader. If the command ran with <see cref="System.Data.CommandBehavior.CloseConnection" />,
    /// the connection is closed with it.
    /// </summary>
    public override void Close()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        _cursor?.Dispose();
        _connectionToClose?.Close();
    }

    // The row the reader is positioned on. Before the first Read(), after the last row and on a closed
    // reader there is none: ADO.NET readers throw InvalidOperationException then, not
    // ArgumentOutOfRangeException from an index.
    private IReadOnlyList<object?> CurrentRow()
    {
        if (_closed)
        {
            throw new InvalidOperationException("Invalid attempt to read from a closed reader.");
        }

        if (_cursorOnRow)
        {
            return _cursor!.Row;
        }

        if (_position < 0 || _position >= _rows.Count)
        {
            throw new InvalidOperationException(
                _position < 0
                    ? "No current row: call Read() before reading a value."
                    : "No current row: Read() already returned false.");
        }

        return _rows[_position];
    }

    public override bool GetBoolean(int ordinal) => Convert.ToBoolean(this[ordinal], CultureInfo.InvariantCulture);
    public override byte GetByte(int ordinal) => Convert.ToByte(this[ordinal], CultureInfo.InvariantCulture);

    /// <summary>
    /// Copies bytes of a BLOB value. With a <see langword="null" /> <paramref name="buffer" /> it returns the
    /// total length instead.
    /// </summary>
    public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length)
    {
        var blob = this[ordinal] as byte[]
            ?? throw new InvalidCastException($"Column '{GetName(ordinal)}' does not hold a BLOB.");
        return CopyRange(blob, dataOffset, buffer, bufferOffset, length);
    }

    public override char GetChar(int ordinal) => Convert.ToChar(this[ordinal], CultureInfo.InvariantCulture);

    /// <summary>
    /// Copies characters of a text value. With a <see langword="null" /> <paramref name="buffer" /> it returns
    /// the total length instead.
    /// </summary>
    public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length)
        => CopyRange(GetString(ordinal).ToCharArray(), dataOffset, buffer, bufferOffset, length);

    // Shared by GetBytes and GetChars. Reading past the end copies nothing and returns 0.
    private static long CopyRange<T>(T[] source, long dataOffset, T[]? buffer, int bufferOffset, int length)
    {
        if (buffer is null)
        {
            return source.Length;
        }

        ArgumentOutOfRangeException.ThrowIfNegative(dataOffset);
        ArgumentOutOfRangeException.ThrowIfNegative(bufferOffset);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        if (bufferOffset > buffer.Length || length > buffer.Length - bufferOffset)
        {
            throw new ArgumentOutOfRangeException(nameof(length), "The buffer is too small for the requested range.");
        }

        if (dataOffset >= source.Length)
        {
            return 0;
        }

        var count = (int)Math.Min(length, source.Length - dataOffset);
        Array.Copy(source, dataOffset, buffer, bufferOffset, count);
        return count;
    }

    public override string GetDataTypeName(int ordinal)
        => _declaredTypes.Count > ordinal && _declaredTypes[ordinal] is { } declaredType
            ? declaredType
            : GetFieldType(ordinal).Name;

    // A date is TEXT (what this provider writes) or a number: SQLite's own date functions produce a
    // Julian day (REAL, or INTEGER for whole days). Every date method goes through ToDateTime.
    public override DateTime GetDateTime(int ordinal)
        => ToDateTime(this[ordinal], text => DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));

    // A decimal column is TEXT; a decimal computed by the query (SUM, arithmetic, ...) is REAL.
    public override decimal GetDecimal(int ordinal)
        => this[ordinal] switch
        {
            double real => RealToDecimal.Convert15(real),
            var value => Convert.ToDecimal(value, CultureInfo.InvariantCulture),
        };

    public override double GetDouble(int ordinal) => Convert.ToDouble(this[ordinal], CultureInfo.InvariantCulture);

    /// <summary>Enumerates the remaining rows (as <see cref="DbDataRecord" />), not the values of one row.</summary>
    public override IEnumerator GetEnumerator() => new DbEnumerator(this);

    [return: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicProperties)]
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

        // Without rows no value can contradict the declared type, so it decides as it does in SQLite.
        if (_rows.Count == 0 && declaredType is not null)
        {
            return TypeOfAffinity(declaredType);
        }

        // EF Core's buffered reader (used when a retrying execution strategy is configured) calls
        // GetFieldType/GetDataTypeName BEFORE any row is read (position == -1), so the type must
        // never come from the current row. Infer from the first row's value instead; with no rows
        // (or a null first value) the type is unknowable, so report object. The types are written out,
        // instead of calling GetType(), so that the trimmer knows which ones can be returned.
        return (_rows.Count > 0 && _rows[0].Count > ordinal ? _rows[0][ordinal] : null) switch
        {
            long => typeof(long),
            double => typeof(double),
            string => typeof(string),
            byte[] => typeof(byte[]),
            _ => typeof(object),
        };
    }

    // The rules of https://sqlite.org/datatype3.html#determination_of_column_affinity, in their order. A column of any
    // other type (DECIMAL, DATETIME, BOOLEAN, ...) has the NUMERIC affinity and may hold numbers or text.
    [return: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicProperties)]
    private static Type TypeOfAffinity(string declaredType)
    {
        if (Has("INT"))
        {
            return typeof(long);
        }

        if (Has("CHAR") || Has("CLOB") || Has("TEXT"))
        {
            return typeof(string);
        }

        if (Has("BLOB"))
        {
            return typeof(byte[]);
        }

        return Has("REAL") || Has("FLOA") || Has("DOUB") ? typeof(double) : typeof(object);

        bool Has(string part) => declaredType.Contains(part, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Describes the columns of the current result set: name, position, CLR type and declared type. The server does not
    /// say which table a column comes from, so everything that depends on it (keys, nullability, ...) is
    /// <see langword="null"/>. The type is <see cref="object"/> when the values of the column have different types.
    /// </summary>
    public ReadOnlyCollection<DbColumn> GetColumnSchema()
    {
        if (_closed)
        {
            throw new InvalidOperationException("Invalid attempt to read the schema of a closed reader.");
        }

        var columns = new DbColumn[FieldCount];
        for (var i = 0; i < columns.Length; i++)
        {
            columns[i] = new TursoColumn(GetName(i), i, GetSchemaType(i), GetDataTypeName(i));
        }

        return Array.AsReadOnly(columns);
    }

    // DataTable.Load converts every value to this type, and a 2.5 converted to long becomes 2 without an error. SQLite
    // does not enforce the declared type, so all the values decide, and not the first one as in GetFieldType.
    [return: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicProperties)]
    private Type GetSchemaType(int ordinal)
    {
        if (_cursor is not null)
        {
            return typeof(object); // most values have not been read yet
        }

        bool hasLong = false, hasDouble = false, hasText = false, hasBlob = false;
        foreach (var row in _rows)
        {
            switch (row[ordinal])
            {
                case long:
                    hasLong = true;
                    break;
                case double:
                    hasDouble = true;
                    break;
                case string:
                    hasText = true;
                    break;
                case byte[]:
                    hasBlob = true;
                    break;
            }
        }

        return (hasLong, hasDouble, hasText, hasBlob) switch
        {
            (false, false, false, false) => GetFieldType(ordinal),
            (true, false, false, false) => typeof(long),
            (false, true, false, false) => typeof(double),
            (false, false, true, false) => typeof(string),
            (false, false, false, true) => typeof(byte[]),
            _ => typeof(object),
        };
    }

    /// <summary>
    /// The same description as <see cref="GetColumnSchema"/> in the form that <c>DataTable.Load</c> and older tools use:
    /// one row per column. <see langword="null"/> when the statement returns no columns.
    /// </summary>
    public override DataTable? GetSchemaTable()
    {
        var columns = GetColumnSchema();
        if (columns.Count == 0)
        {
            return null;
        }

        var table = new DataTable("SchemaTable") { Locale = CultureInfo.InvariantCulture };
        table.Columns.Add(SchemaTableColumn.ColumnName, typeof(string));
        table.Columns.Add(SchemaTableColumn.ColumnOrdinal, typeof(int));
        table.Columns.Add(SchemaTableColumn.ColumnSize, typeof(int));
        table.Columns.Add(SchemaTableColumn.NumericPrecision, typeof(short));
        table.Columns.Add(SchemaTableColumn.NumericScale, typeof(short));
        AddTypeColumn(table);
        table.Columns.Add("DataTypeName", typeof(string));
        table.Columns.Add(SchemaTableColumn.AllowDBNull, typeof(bool));
        table.Columns.Add(SchemaTableColumn.IsKey, typeof(bool));
        table.Columns.Add(SchemaTableColumn.IsUnique, typeof(bool));
        table.Columns.Add(SchemaTableColumn.BaseColumnName, typeof(string));
        table.Columns.Add(SchemaTableColumn.BaseTableName, typeof(string));
        foreach (var column in columns)
        {
            // What is not set stays DBNull: unknown.
            var row = table.NewRow();
            row[SchemaTableColumn.ColumnName] = column.ColumnName;
            row[SchemaTableColumn.ColumnOrdinal] = column.ColumnOrdinal;
            row[SchemaTableColumn.ColumnSize] = column.ColumnSize;
            row[SchemaTableColumn.DataType] = column.DataType;
            row["DataTypeName"] = column.DataTypeName;
            table.Rows.Add(row);
        }

        return table;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2111", Justification = "The column holds references to types and never creates a Type.")]
    private static void AddTypeColumn(DataTable table)
        => table.Columns.Add(SchemaTableColumn.DataType, typeof(Type));

    private sealed class TursoColumn : DbColumn
    {
        public TursoColumn(
            string name,
            int ordinal,
            [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicProperties)] Type type,
            string typeName)
        {
            ColumnName = name;
            ColumnOrdinal = ordinal;
            ColumnSize = -1; // no limit: DataTable.Load takes a missing size as a maximum length of 0
            DataType = type;
            DataTypeName = typeName;
        }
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
        ArgumentNullException.ThrowIfNull(name);

        // Built once on first use; the first column wins when names repeat, like the linear scan it replaces.
        if (_ordinals is null)
        {
            var ordinals = new Dictionary<string, int>(_columns.Count, StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < _columns.Count; i++)
            {
                ordinals.TryAdd(_columns[i], i);
            }

            _ordinals = ordinals;
        }

        if (_ordinals.TryGetValue(name, out var ordinal))
        {
            return ordinal;
        }

        // DbDataReader.GetOrdinal is documented to throw IndexOutOfRangeException for an unknown column.
#pragma warning disable CA2201
        throw new IndexOutOfRangeException($"No column named '{name}'.");
#pragma warning restore CA2201
    }

    /// <summary>
    /// Reads a text value, or converts a number to its invariant text (as Microsoft.Data.Sqlite does).
    /// NULL and BLOB values throw <see cref="InvalidCastException" />.
    /// </summary>
    public override string GetString(int ordinal)
        => this[ordinal] switch
        {
            string text => text,
            DBNull => throw new InvalidCastException($"Column '{GetName(ordinal)}' is NULL."),
            byte[] => throw new InvalidCastException($"Column '{GetName(ordinal)}' holds a BLOB, not text."),
            var other => Convert.ToString(other, CultureInfo.InvariantCulture)!,
        };
    public override object GetValue(int ordinal) => this[ordinal];

    // A boxed number can be unboxed as an enum but not as a nullable enum, which needs a boxed enum. The number is
    // read with the same range checks as for the enum that is not nullable.
    private object GetEnum(Type enumType, int ordinal)
        => Enum.ToObject(enumType, Type.GetTypeCode(enumType) switch
        {
            TypeCode.Byte => GetByte(ordinal),
            TypeCode.SByte => checked((sbyte)GetInt64(ordinal)),
            TypeCode.Int16 => GetInt16(ordinal),
            TypeCode.UInt16 => checked((ushort)GetInt64(ordinal)),
            TypeCode.Int32 => GetInt32(ordinal),
            TypeCode.UInt32 => checked((uint)GetInt64(ordinal)),
            _ => GetInt64(ordinal),
        });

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

        if (typeof(T) == typeof(Half))
        {
            return (T)(object)(Half)GetDouble(ordinal);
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
            if (Nullable.GetUnderlyingType(typeof(T)) is not null)
            {
                return (T)GetEnum(type, ordinal);
            }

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

        if (type == typeof(Half))
        {
            return (T)(object)(Half)GetDouble(ordinal);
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

    /// <summary>
    /// Reads a date with its offset. A text without an offset, and a number (a Julian day), are taken as UTC.
    /// </summary>
    /// <exception cref="InvalidCastException">The value is NULL.</exception>
    public DateTimeOffset GetDateTimeOffset(int ordinal)
    {
        var value = NotNull(ordinal);
        return value is long or double
            ? new DateTimeOffset(ToDateTime(value, _ => default), TimeSpan.Zero)
            : DateTimeOffset.Parse(
                Convert.ToString(value, CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal);
    }

    private DateOnly GetDateOnly(int ordinal)
    {
        var value = this[ordinal];
        return value is long or double
            ? DateOnly.FromDateTime(ToDateTime(value, _ => default))
            : DateOnly.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture);
    }

    private TimeOnly GetTimeOnly(int ordinal)
        => TimeOnly.Parse(Convert.ToString(this[ordinal], CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture);

    private object NotNull(int ordinal)
        => this[ordinal] is var value and not DBNull
            ? value
            : throw new InvalidCastException($"Column '{GetName(ordinal)}' is NULL.");

    /// <summary>Reads an interval. A number is a count of days, not of ticks.</summary>
    /// <exception cref="InvalidCastException">The value is NULL.</exception>
    public TimeSpan GetTimeSpan(int ordinal)
    {
        var value = NotNull(ordinal);
        return value switch
        {
            long wholeDays => TimeSpan.FromDays(wholeDays),
            double days => TimeSpan.FromDays(days),
            _ => TimeSpan.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture),
        };
    }

    // A number is a Julian day; anything else is text for <paramref name="parseText" />.
    private static DateTime ToDateTime(object value, Func<string, DateTime> parseText)
        => value switch
        {
            long julianDay => FromJulianDate(julianDay),
            double julianDay => FromJulianDate(julianDay),
            _ => parseText(Convert.ToString(value, CultureInfo.InvariantCulture)!),
        };

    private byte[] GetBlob(int ordinal)
        => (byte[])this[ordinal];

    private static DateTime FromJulianDate(double julianDate)
    {
        // Same algorithm as Microsoft.Data.Sqlite (from SQLite's date.c). The names below replace the one-letter
        // ones of date.c: iJD = julianMs, Z = dayNumber, A = centuryStep, B = shifted, C = yearStep, D = leapDays,
        // E = monthStep, X1 = monthDays.
        var julianMs = (long)(julianDate * 86400000.0 + 0.5);
        var dayNumber = (int)((julianMs + 43200000) / 86400000);
        var centuryStep = (int)((dayNumber - 1867216.25) / 36524.25);
        centuryStep = dayNumber + 1 + centuryStep - (centuryStep / 4);
        var shifted = centuryStep + 1524;
        var yearStep = (int)((shifted - 122.1) / 365.25);
        var leapDays = (36525 * (yearStep & 32767)) / 100;
        var monthStep = (int)((shifted - leapDays) / 30.6001);
        var monthDays = (int)(30.6001 * monthStep);
        var day = shifted - leapDays - monthDays;
        var month = monthStep < 14 ? monthStep - 1 : monthStep - 13;
        var year = month > 2 ? yearStep - 4716 : yearStep - 4715;

        var secondOfDay = (int)((julianMs + 43200000) % 86400000);
        var fracSecond = secondOfDay / 1000.0;
        secondOfDay = (int)fracSecond;
        fracSecond -= secondOfDay;
        var hour = secondOfDay / 3600;
        secondOfDay -= hour * 3600;
        var minute = secondOfDay / 60;
        fracSecond += secondOfDay - minute * 60;

        var second = (int)fracSecond;
        var millisecond = (int)Math.Round((fracSecond - second) * 1000.0);

        return new DateTime(year, month, day, hour, minute, second, millisecond);
    }

    public override int GetValues(object[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var row = CurrentRow();
        var count = Math.Min(values.Length, row.Count);
        for (var i = 0; i < count; i++)
        {
            values[i] = row[i] ?? DBNull.Value;
        }
        return count;
    }

    public override bool IsDBNull(int ordinal) => this[ordinal] is DBNull;

    /// <summary>Moves to the next result set of a batch; a plain command has only one, so it returns false.</summary>
    public override bool NextResult()
    {
        if (_closed)
        {
            throw new InvalidOperationException("Invalid attempt to call NextResult when the reader is closed.");
        }

        if (_resultSetIndex + 1 >= _resultSets.Count)
        {
            return false;
        }

        _resultSetIndex++;
        (_columns, _declaredTypes, _rows) = Describe(_resultSets[_resultSetIndex]);
        _ordinals = null;
        _position = -1;
        return true;
    }

    public override bool Read()
    {
        if (_closed)
        {
            throw new InvalidOperationException("Invalid attempt to call Read when the reader is closed.");
        }

        return MoveNext() || (_cursor is not null && Continue(_cursor.Read()));
    }

    /// <summary>
    /// Moves to the next row. The rows are in memory already, so it completes at once; with <c>Streaming=true</c> it may
    /// have to wait for the server.
    /// </summary>
    public override Task<bool> ReadAsync(CancellationToken cancellationToken)
        => _cursor is null || _closed || cancellationToken.IsCancellationRequested
            ? base.ReadAsync(cancellationToken)
            : ReadCursorAsync(_cursor, cancellationToken);

    private async Task<bool> ReadCursorAsync(HranaCursor cursor, CancellationToken cancellationToken)
        => MoveNext() || Continue(await cursor.ReadAsync(cancellationToken).ConfigureAwait(false));

    // Moves among the rows in memory. Stays one past the end once they ran out instead of counting up for ever.
    private bool MoveNext()
    {
        _cursorOnRow = false;
        if (_position < _rows.Count)
        {
            _position++;
        }

        return _position < _rows.Count;
    }

    private bool Continue(bool hasRow) => _cursorOnRow = hasRow;
}

/// <summary>One result set of a reader: the columns, their declared types and the rows.</summary>
internal readonly record struct ReaderResultSet(
    IReadOnlyList<string> Columns,
    IReadOnlyList<string?>? DeclaredTypes,
    IReadOnlyList<IReadOnlyList<object?>> Rows);
