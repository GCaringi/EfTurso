namespace EfTurso.Client;

/// <summary>
/// Result of a single Hrana "execute" request.
/// </summary>
internal sealed record HranaExecuteResult(
    IReadOnlyList<string> Columns,
    IReadOnlyList<string?> DeclaredTypes,
    IReadOnlyList<IReadOnlyList<object?>> Rows,
    long AffectedRowCount,
    long? LastInsertRowid);
