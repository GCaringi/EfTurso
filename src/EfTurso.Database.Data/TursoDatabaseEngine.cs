using EfTurso.Client;

namespace EfTurso.Database.Data;

/// <summary>Turso Database, the engine written in Rust.</summary>
internal sealed class TursoDatabaseEngine : LocalEngine
{
    public static readonly TursoDatabaseEngine Instance = new();

    public override bool ServerLeavesForeignKeysOff => true;

    public override ITursoClient Open(string path, TursoOpenMode mode, bool foreignKeys) => new TursoDatabaseClient(path, mode, foreignKeys);
}
