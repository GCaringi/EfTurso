using System.Data.Common;

namespace EfTurso.Client;

/// <summary>An error of a database, wherever the database is. The error of a server is a <see cref="HranaException"/>.</summary>
/// <remarks>
/// Derives from <see cref="DbException"/>, the type ADO.NET consumers (Dapper, EF Core, user code) catch for
/// provider errors.
/// </remarks>
public class TursoException : DbException
{
    internal TursoException(string message) : base(message)
    {
    }

    internal TursoException(string message, Exception innerException) : base(message, innerException)
    {
    }

    internal TursoException(string message, string? sqliteCode) : base(message)
        => SqliteCode = sqliteCode;

    /// <summary>
    /// The SQLite code of the error of a statement, for example <c>SQLITE_CONSTRAINT</c>. It is what tells a constraint
    /// violation from a syntax error. <see langword="null"/> when the error does not come from a statement, or when the
    /// server sent no code.
    /// </summary>
    public string? SqliteCode { get; }

    /// <summary>
    /// Which statement of a batch failed, and how many the batch had; <see langword="null"/> for a single statement
    /// and when the server rejected the batch as a whole. EF Core gets from it the entity that caused the error (#143).
    /// </summary>
    internal (int Index, int Count)? FailedStatement { get; init; }
}
