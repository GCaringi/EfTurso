using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;

namespace EfTurso.Client;

/// <summary>
/// ADO.NET parameter for Turso/libSQL.
/// </summary>
public sealed class TursoParameter : DbParameter
{
    private string _parameterName = string.Empty;
    private string _sourceColumn = string.Empty;

    /// <summary>Creates a parameter without a name. It needs one before the command runs.</summary>
    public TursoParameter()
    {
    }

    /// <summary>Creates a parameter with a name and a value.</summary>
    /// <param name="parameterName">The name, with or without its <c>@</c>, <c>:</c> or <c>$</c>.</param>
    /// <param name="value">The value. <see langword="null"/> and <see cref="DBNull.Value"/> are both NULL.</param>
    public TursoParameter(string? parameterName, object? value)
    {
        ParameterName = parameterName;
        Value = value;
    }

    // C# converts the constant 0 to any enum, and prefers that to object: without this overload
    // new TursoParameter("@count", 0) would be a parameter of type AnsiString without a value, stored as NULL.
    /// <inheritdoc cref="TursoParameter(string?, object?)"/>
    public TursoParameter(string? parameterName, int value)
        : this(parameterName, (object)value)
    {
    }

    // And without this one a char would become an int, and be stored as its number instead of as text.
    /// <inheritdoc cref="TursoParameter(string?, object?)"/>
    public TursoParameter(string? parameterName, char value)
        : this(parameterName, (object)value)
    {
    }

    /// <summary>Creates a parameter with a name and a type, whose value is set later. The type has no effect: see <see cref="DbType"/>.</summary>
    /// <param name="parameterName">The name, with or without its <c>@</c>, <c>:</c> or <c>$</c>.</param>
    /// <param name="dbType">Any type but <see cref="DbType.AnsiString"/>, which is what C# makes of a constant zero.</param>
    /// <exception cref="ArgumentException"><paramref name="dbType"/> is <see cref="DbType.AnsiString"/>.</exception>
    public TursoParameter(string? parameterName, DbType dbType)
    {
        // The same trap with the other zeros, such as 0L and 0.0. An error, not a NULL in the database.
        if (dbType == DbType.AnsiString)
        {
            throw new ArgumentException(
                "DbType.AnsiString is not accepted here, because C# passes a constant zero such as 0L as this type. "
                + "For a text use DbType.String. For the value zero cast it to object, or set the Value property.",
                nameof(dbType));
        }

        ParameterName = parameterName;
        DbType = dbType;
    }

    /// <summary>
    /// Kept for code that sets it, but it has no effect: the value is stored according to its .NET type, for example a
    /// <see cref="string"/> as text whatever the type says.
    /// </summary>
    public override DbType DbType { get; set; } = DbType.String;

    public override ParameterDirection Direction { get; set; } = ParameterDirection.Input;
    public override bool IsNullable { get; set; }
    [AllowNull]
    public override string ParameterName
    {
        get => _parameterName;
        set => _parameterName = value ?? string.Empty;
    }

    /// <summary>Kept for code that sets it, but it has no effect: a longer value is stored whole, never cut.</summary>
    public override int Size { get; set; }
    [AllowNull]
    public override string SourceColumn
    {
        get => _sourceColumn;
        set => _sourceColumn = value ?? string.Empty;
    }
    public override bool SourceColumnNullMapping { get; set; }
    public override object? Value { get; set; }

    public override void ResetDbType()
    {
        DbType = DbType.String;
    }
}
