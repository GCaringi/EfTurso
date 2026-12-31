#if !TURSO_DATABASE
using EfTurso.Metadata.Internal;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace EfTurso.Migrations.Internal;

/// <summary>
/// This is an internal API that supports the EfTurso infrastructure and not
/// subject to the same compatibility standards as public APIs.
/// The SQL of the Sqlite provider, and vector indexes (#282). SQLite does not have them: on a file they are left out, and
/// <see cref="TursoVectorSearchExtensions.VectorSearch"/> reads every row.
/// </summary>
public class TursoMigrationsSqlGenerator(MigrationsSqlGeneratorDependencies dependencies, IRelationalAnnotationProvider annotationProvider)
    : SqliteMigrationsSqlGenerator(dependencies, annotationProvider)
{
    private bool IsFile => Dependencies.CurrentContext.Context.Database.GetDbConnection() is TursoConnection { LocalPath: not null };

    /// <inheritdoc />
    public override IReadOnlyList<MigrationCommand> Generate(
        IReadOnlyList<MigrationOperation> operations, IModel? model = null, MigrationsSqlGenerationOptions options = MigrationsSqlGenerationOptions.Default)
    {
        // The base class makes two operations of a rename, and nothing says any more that the one dropped is a vector index.
        if (operations.Any(o => IsVectorIndex(o, model)) && IsFile)
        {
            operations = [.. operations.Where(o => !IsVectorIndex(o, model))];
        }

        return base.Generate(operations, model, options);
    }

    /// <inheritdoc />
    protected override void Generate(CreateIndexOperation operation, IModel? model, MigrationCommandListBuilder builder, bool terminate = true)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(builder);
        if (VectorIndexOptions.Read(operation) is not { } options)
        {
            base.Generate(operation, model, builder, terminate);
            return;
        }

        // Also the indexes that the base class creates again after it rebuilt a table.
        if (IsFile)
        {
            return;
        }

        if (operation.IsUnique || operation.Columns is not [var column])
        {
            throw new InvalidOperationException($"The vector index '{operation.Name}' must be on one column and not unique: libSQL would crash.");
        }

        var helper = Dependencies.SqlGenerationHelper;
        builder.Append("CREATE INDEX ").Append(helper.DelimitIdentifier(operation.Name))
            .Append(" ON ").Append(helper.DelimitIdentifier(operation.Table))
            .Append(" (").Append(options.ToSql(helper.DelimitIdentifier(column))).Append(")");
        if (terminate)
        {
            builder.AppendLine(helper.StatementTerminator);
            EndStatement(builder);
        }
    }

    private static bool IsVectorIndex(MigrationOperation operation, IModel? model)
        => operation switch
        {
            CreateIndexOperation or DropIndexOperation => VectorIndexOptions.Read(operation) is not null,
            RenameIndexOperation { Table: { } table } rename
                => model?.GetRelationalModel().FindTable(table, rename.Schema)?.Indexes.FirstOrDefault(i => i.Name == rename.NewName) is { } index
                    && VectorIndexOptions.Read(index) is not null,
            _ => false,
        };
}
#endif
