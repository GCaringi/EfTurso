using EfTurso.Client;
using EfTurso.Data;
using EfTurso.TestInfrastructure;

namespace EfTurso.FunctionalTests.TestUtilities;

internal static class TestConnection
{
    /// <summary>A closed connection to the selected test target, a server or a file.</summary>
    public static TursoConnection Create()
        => new TursoSqliteDataSource(TursoTestTarget.ConnectionString).CreateConnection();
}
