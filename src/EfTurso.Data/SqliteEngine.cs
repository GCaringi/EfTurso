using EfTurso.Client;

namespace EfTurso.Data;

/// <summary>Opens local files with SQLite.</summary>
internal sealed class SqliteEngine : LocalEngine
{
    public static readonly SqliteEngine Instance = new();

    public override ITursoClient Open(string path, TursoOpenMode mode, bool foreignKeys) => new SqliteClient(path, mode, foreignKeys);
}
