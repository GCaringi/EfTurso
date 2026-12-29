using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;

namespace EfTurso.Client;

/// <summary>
/// ADO.NET parameter for Turso/libSQL.
/// </summary>
public sealed class TursoParameter : DbParameter
{
    public override DbType DbType { get; set; }
    private string _parameterName = string.Empty;
    private string _sourceColumn = string.Empty;

    public override ParameterDirection Direction { get; set; } = ParameterDirection.Input;
    public override bool IsNullable { get; set; }
    [AllowNull]
    public override string ParameterName
    {
        get => _parameterName;
        set => _parameterName = value ?? string.Empty;
    }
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
