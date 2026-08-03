using System.Data;
using System.Data.Common;

namespace Turso.Data;

/// <summary>
/// ADO.NET transaction for Turso/libSQL.
/// Transactions are modeled by sending BEGIN / COMMIT / ROLLBACK statements
/// over the same Hrana stream.
/// </summary>
public sealed class TursoTransaction : DbTransaction
{
    private bool _disposed;

    internal TursoTransaction(TursoConnection connection, IsolationLevel isolationLevel)
    {
        DbConnection = connection;
        IsolationLevel = isolationLevel;
    }

    public override IsolationLevel IsolationLevel { get; }

    protected override DbConnection? DbConnection { get; }

    public override void Commit()
    {
        // TODO: Send COMMIT via Hrana pipeline
    }

    public override void Rollback()
    {
        // TODO: Send ROLLBACK via Hrana pipeline
    }

    protected override void Dispose(bool disposing)
    {
        if (!_disposed && disposing)
        {
            // Rollback if not committed
            _disposed = true;
        }
        base.Dispose(disposing);
    }
}
