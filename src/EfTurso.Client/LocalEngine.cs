namespace EfTurso.Client;

/// <summary>
/// An engine that runs a database inside the process. This package has none, because it only talks to servers: the package
/// that brings the native library, such as EfTurso.Data, provides it.
/// </summary>
internal abstract class LocalEngine
{
    /// <summary>Opens a file, which is created if it does not exist, or <c>:memory:</c>.</summary>
    public abstract ITursoClient Open(string path);
}
