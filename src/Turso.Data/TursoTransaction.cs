using System.Data;
using System.Data.Common;

namespace Turso.Data;

/// <summary>
/// ADO.NET transaction for Turso/libSQL.
/// Transactions are modeled by sending BEGIN / COMMIT / ROLLBACK statements
/// over the same Hrana stream (the stream baton is managed by the connection's
/// <see cref="HranaHttpClient"/>).
/// </summary>
public sealed class TursoTransaction : DbTransaction
{
    private readonly TursoConnection _connection;
    private bool _completed;

    internal TursoTransaction(TursoConnection connection, IsolationLevel isolationLevel)
    {
        _connection = connection;
        DbConnection = connection;
        IsolationLevel = isolationLevel;
        Execute("BEGIN");
    }

    public override IsolationLevel IsolationLevel { get; }

    protected override DbConnection? DbConnection { get; }

    public override void Commit()
    {
        Execute("COMMIT");
        _completed = true;
    }

    public override void Rollback()
    {
        Execute("ROLLBACK");
        _completed = true;
    }

    private void Execute(string sql)
    {
        var client = _connection.Client
            ?? throw new InvalidOperationException("The connection is not open.");
        client.ExecuteStmt(sql, null, null, wantRows: false);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_completed)
        {
            try
            {
                // Roll back if the transaction was not committed or rolled back
                Execute("ROLLBACK");
            }
            catch
            {
                // Best effort — the stream may already have been closed by the server
            }
        }
        base.Dispose(disposing);
    }
}
