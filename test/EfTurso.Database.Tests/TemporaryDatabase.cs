using EfTurso.Client;
using EfTurso.Database.Data;

namespace EfTurso.Database.Tests;

/// <summary>A folder of its own for the file of one test. Deleting it fails if a connection was not closed.</summary>
internal sealed class TemporaryDatabase : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("efturso-").FullName;

    public string FilePath => Path.Combine(_folder, "App.db");

    public string ConnectionString => $"Data Source={FilePath}";

    public TursoConnection Open()
    {
        var connection = new TursoDatabaseDataSource(ConnectionString).CreateConnection();
        connection.Open();
        return connection;
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);
}

internal static class ConnectionExtensions
{
    public static int Run(this TursoConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Create(connection, sql, parameters);
        return command.ExecuteNonQuery();
    }

    public static object? Scalar(this TursoConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Create(connection, sql, parameters);
        return command.ExecuteScalar();
    }

    private static TursoCommand Create(TursoConnection connection, string sql, (string Name, object? Value)[] parameters)
    {
        var command = new TursoCommand(sql, connection) { Transaction = connection.CurrentTransaction };
        foreach (var (name, value) in parameters)
        {
            command.Parameters.Add(new TursoParameter { ParameterName = name, Value = value });
        }

        return command;
    }
}
