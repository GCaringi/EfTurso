namespace EfTurso.Client;

/// <summary>
/// An engine that runs a database inside the process. This package has none, because it only talks to servers: the package
/// that brings the native library, such as EfTurso.Data, provides it.
/// </summary>
internal abstract class LocalEngine
{
    /// <summary>Opens a file or <c>:memory:</c>.</summary>
    /// <param name="path">The file.</param>
    /// <param name="mode">Whether it is created and written.</param>
    /// <param name="foreignKeys">Whether the foreign keys are enforced.</param>
    public abstract ITursoClient Open(string path, TursoOpenMode mode, bool foreignKeys);
}
