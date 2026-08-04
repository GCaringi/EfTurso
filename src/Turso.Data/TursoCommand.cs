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
        // Hrana over HTTP has no statement cancellation
    }

    public override int ExecuteNonQuery()
    {
        var result = ExecuteCore(wantRows: false);
        return checked((int)result.AffectedRowCount);
    }

    public override object? ExecuteScalar()
    {
        var result = ExecuteCore(wantRows: true);
        if (result.Rows.Count == 0 || result.Columns.Count == 0)
        {
            return null;
        }
        var value = result.Rows[0][0];
        return value is DBNull ? null : value;
    }

    public override void Prepare()
    {
        // Hrana does not support prepared statements explicitly — statements are sent as text
    }

    protected override DbParameter CreateDbParameter()
        => new TursoParameter();

    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
    {
        var result = ExecuteCore(wantRows: true);
        return new TursoDataReader(result.Columns, result.Rows);
    }

    private HranaExecuteResult ExecuteCore(bool wantRows)
    {
        var connection = Connection ?? throw new InvalidOperationException("The command has no connection.");
        connection.EnsureOpen();
        var client = connection.Client!;

        if (string.IsNullOrWhiteSpace(CommandText))
        {
            throw new InvalidOperationException("CommandText is empty.");
        }

        // Map ADO.NET parameters to Hrana named args (SQL uses :name, @name or $name bindings).
        var namedArgs = new List<NamedArg>(_parameters.Count);
        foreach (var parameter in _parameters)
        {
            var tursoParameter = (TursoParameter)parameter;
            var name = (tursoParameter.ParameterName ?? string.Empty).TrimStart('@', ':', '$');
            namedArgs.Add(new NamedArg(name, HranaHttpClient.EncodeValue(tursoParameter.Value)));
        }

        return client.ExecuteStmt(CommandText, null, namedArgs, wantRows);
    }
}
