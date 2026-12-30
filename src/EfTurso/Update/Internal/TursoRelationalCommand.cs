using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;

#if TURSO_DATABASE
namespace EfTurso.Database.Update.Internal;
#else
namespace EfTurso.Update.Internal;
#endif

/// <summary>
/// The command of a <c>SaveChanges</c> batch: one text with several statements, which <see cref="TursoCommand"/> sends
/// as one Hrana batch. It is still a single <see cref="DbCommand"/> for EF Core, so logging and command interceptors
/// work as for any other command.
/// </summary>
public class TursoRelationalCommand : RelationalCommand
{
    /// <summary>
    /// This is an internal API that supports the EfTurso infrastructure and not
    /// subject to the same compatibility standards as public APIs.
    /// </summary>
    public TursoRelationalCommand(RelationalCommandBuilderDependencies dependencies, IRelationalCommand command)
        : base(dependencies, command.CommandText, command.LogCommandText, command.Parameters)
    {
    }

    // See TursoCommand.RowChecks. Null for a batch that runs in the transaction of EF Core or of the application.
    internal IReadOnlyList<bool>? RowChecks { get; set; }

    /// <inheritdoc />
    public override DbCommand CreateDbCommand(
        RelationalCommandParameterObject parameterObject, Guid commandId, DbCommandMethod commandMethod)
    {
        // An interceptor may return a command of its own type here. It runs as it is: a single statement works, several
        // are rejected by the server unless MaxBatchSize(1) is set.
        var command = base.CreateDbCommand(parameterObject, commandId, commandMethod);
        if (command is TursoCommand tursoCommand)
        {
            tursoCommand.SplitStatements = true;
            tursoCommand.RowChecks = RowChecks;
        }

        return command;
    }
}
