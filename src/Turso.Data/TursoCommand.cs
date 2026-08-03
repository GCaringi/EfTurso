using System.Data;
using System.Data.Common;

namespace Turso.Data;

/// <summary>
/// ADO.NET command for Turso/libSQL.
/// </summary>
public sealed class TursoCommand : DbCommand
{
    private TursoParameterCollection _parameters = new();

    public TursoCommand()
    {
    }

    public TursoCommand(string commandText, TursoConnection connection)
    {
        CommandText = commandText;
        Connection = connection;
    }

    public override string? CommandText { get; set; }

    public override int CommandTimeout { get; set; }

    public override CommandType CommandType { get; set; }

    public override bool DesignTimeVisible { get; set; }

    public override UpdateRowSource UpdatedRowSource { get; set; }

    protected override DbConnection? DbConnection { get; set; }
    protected override DbParameterCollection DbParameterCollection => _parameters;
    protected override DbTransaction? DbTransaction { get; set; }

    public new TursoConnection? Connection
    {
        get => (TursoConnection?)DbConnection;
        set => DbConnection = value;
    }

    public override void Cancel()
    {
        // Not supported by Hrana protocol
    }

    public override int ExecuteNonQuery()
    {
        // TODO: Implement via Hrana pipeline
        return -1;
    }

    public override object? ExecuteScalar()
    {
        // TODO: Implement via Hrana pipeline
        return null;
    }

    public override void Prepare()
    {
        // Hrana does not support prepared statements explicitly — statements are sent as text
    }

    protected override DbParameter CreateDbParameter()
        => new TursoParameter();

    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
    {
        // TODO: Execute via Hrana pipeline, return TursoDataReader
        return new TursoDataReader();
    }
}
