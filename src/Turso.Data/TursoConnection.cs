using System.Data;
using System.Data.Common;

namespace Turso.Data;

/// <summary>
/// ADO.NET connection for Turso/libSQL via the Hrana protocol.
/// </summary>
public sealed class TursoConnection : DbConnection
{
    private string? _connectionString;
    private ConnectionState _state = ConnectionState.Closed;

    public TursoConnection()
    {
    }

    public TursoConnection(string? connectionString)
    {
        _connectionString = connectionString;
    }

    public override string? ConnectionString
    {
        get => _connectionString;
        set => _connectionString = value;
    }

    public override string Database => "turso";
    public override string DataSource => _connectionString ?? string.Empty;
    public override string ServerVersion => "libSQL (Hrana)";

    public override ConnectionState State => _state;

    public override void ChangeDatabase(string databaseName)
        => throw new NotSupportedException("ChangeDatabase is not supported by Turso/libSQL.");

    public override void Close()
    {
        _state = ConnectionState.Closed;
    }

    public override void Open()
    {
        // TODO: Initialize HranaHttpClient and stream (baton)
        _state = ConnectionState.Open;
    }

    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
        => new TursoTransaction(this, isolationLevel);

    protected override DbCommand CreateDbCommand()
        => new TursoCommand { Connection = this };

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Close();
        }
        base.Dispose(disposing);
    }
}
