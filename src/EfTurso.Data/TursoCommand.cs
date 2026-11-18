using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;

namespace EfTurso.Data;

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

    private string? _commandText;

    // ADO.NET declares CommandText as non-nullable for reads and [AllowNull] for writes: an unset command
    // reads as an empty string, which ExecuteCore rejects with a clear message.
    [AllowNull]
    public override string CommandText
    {
        get => _commandText ?? string.Empty;
        set => _commandText = value;
    }

    public override int CommandTimeout { get; set; }

    public override CommandType CommandType { get; set; }

    public override bool DesignTimeVisible { get; set; }

    public override UpdateRowSource UpdatedRowSource { get; set; }

    protected override DbConnection? DbConnection { get; set; }
    protected override DbParameterCollection DbParameterCollection => _parameters;
    // TODO: DbTransaction is never read by ExecuteCore/ExecuteCoreAsync, so a command's assigned
    // Transaction is not validated/enforced against the connection's active transaction (unlike
    // SqlClient/Sqlite, which throw when they mismatch). Deferred as a future enhancement.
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
        return new TursoDataReader(result.Columns, result.DeclaredTypes, result.Rows);
    }

    protected override async Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken)
    {
        var result = await ExecuteCoreAsync(wantRows: true, cancellationToken).ConfigureAwait(false);
        return new TursoDataReader(result.Columns, result.DeclaredTypes, result.Rows);
    }

    public override async Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken)
    {
        var result = await ExecuteCoreAsync(wantRows: false, cancellationToken).ConfigureAwait(false);
        return checked((int)result.AffectedRowCount);
    }

    public override async Task<object?> ExecuteScalarAsync(CancellationToken cancellationToken)
    {
        var result = await ExecuteCoreAsync(wantRows: true, cancellationToken).ConfigureAwait(false);
        if (result.Rows.Count == 0 || result.Columns.Count == 0)
        {
            return null;
        }
        var value = result.Rows[0][0];
        return value is DBNull ? null : value;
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

        var namedArgs = BuildNamedArgs();

        return client.ExecuteStmt(CommandText, null, namedArgs, wantRows);
    }

    private async Task<HranaExecuteResult> ExecuteCoreAsync(bool wantRows, CancellationToken cancellationToken)
    {
        var connection = Connection ?? throw new InvalidOperationException("The command has no connection.");
        connection.EnsureOpen();
        var client = connection.Client!;

        if (string.IsNullOrWhiteSpace(CommandText))
        {
            throw new InvalidOperationException("CommandText is empty.");
        }

        var namedArgs = BuildNamedArgs();

        return await client.ExecuteStmtAsync(CommandText, null, namedArgs, wantRows, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Maps ADO.NET parameters to Hrana named args (SQL uses :name, @name or $name bindings).
    /// Hrana only binds inputs, so any other <see cref="ParameterDirection"/> is rejected instead of being ignored.
    /// </summary>
    internal List<NamedArg> BuildNamedArgs()
    {
        var namedArgs = new List<NamedArg>(_parameters.Count);
        foreach (var parameter in _parameters)
        {
            var tursoParameter = (TursoParameter)parameter;
            if (tursoParameter.Direction != ParameterDirection.Input)
            {
                throw new NotSupportedException(
                    $"Parameter '{tursoParameter.ParameterName}' has direction {tursoParameter.Direction}; only Input parameters are supported.");
            }
            var name = tursoParameter.ParameterName.TrimStart('@', ':', '$');
            namedArgs.Add(new NamedArg(name, HranaHttpClient.EncodeValue(tursoParameter.Value)));
        }
        return namedArgs;
    }
}
