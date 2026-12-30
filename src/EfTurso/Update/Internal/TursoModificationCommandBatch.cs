using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Update;

#if TURSO_DATABASE
namespace EfTurso.Database.Update.Internal;
#else
namespace EfTurso.Update.Internal;
#endif

/// <summary>
/// Several modification commands of <c>SaveChanges</c> in one request (#143). The base class builds one SQL text and
/// reads the result sets back (generated values, affected rows); this class makes it run as one Hrana batch, limits its
/// size and finds the entity that a failed statement belongs to.
/// </summary>
/// <remarks>
/// When the whole <c>SaveChanges</c> fits in one batch, the transaction travels in the same request too (#275): the
/// server checks how many rows each statement changed and commits by itself. EF Core opens no transaction then, as it
/// does for a single row. When a check fails the server has rolled everything back, and the batch runs again in a
/// transaction of EF Core, which finds the conflict, or not, exactly as it always did.
/// </remarks>
public class TursoModificationCommandBatch : AffectedCountModificationCommandBatch
{
    /// <summary>
    /// The batch is closed when its values are larger than this, whatever the number of rows, so that rows with large
    /// texts or BLOBs do not add up to a request the server refuses. A single row is always sent.
    /// </summary>
    internal const int MaxRequestSize = 4 * 1024 * 1024;

    // What a parameter takes in the JSON of the request besides its value: name, type and punctuation.
    private const int ParameterOverhead = 64;

    private readonly RelationalCommandBuilderDependencies _commandDependencies;

    // For each modification command, how many SQL statements it became and their estimated size in the request.
    private readonly List<(int Statements, long Size)> _parts = [];
    private long _size;

    // For each statement whether it must change one row, when the batch can run in one request; otherwise null.
    private bool[]? _rowChecks;
    private TursoRelationalCommand? _command;
    private bool _rowCheckFailed;

    /// <summary>
    /// This is an internal API that supports the EfTurso infrastructure and not
    /// subject to the same compatibility standards as public APIs.
    /// </summary>
    public TursoModificationCommandBatch(
        ModificationCommandBatchFactoryDependencies dependencies,
        RelationalCommandBuilderDependencies commandDependencies,
        int maxBatchSize)
        : base(dependencies, maxBatchSize)
        => _commandDependencies = commandDependencies;

    /// <inheritdoc />
    protected override void AddCommand(IReadOnlyModificationCommand modificationCommand)
    {
        var start = SqlBuilder.Length;
        base.AddCommand(modificationCommand);

        var sql = SqlBuilder.ToString(start, SqlBuilder.Length - start);
        var size = sql.Length + EstimateParameters(modificationCommand);
        _parts.Add((SqlStatementSplitter.Split(sql).Count, size));
        _size += size;
    }

    /// <inheritdoc />
    protected override void RollbackLastCommand(IReadOnlyModificationCommand modificationCommand)
    {
        base.RollbackLastCommand(modificationCommand);
        _size -= _parts[^1].Size;
        _parts.RemoveAt(_parts.Count - 1);
    }

    /// <inheritdoc />
    protected override bool IsValid()
        => _size <= MaxRequestSize && base.IsValid();

    /// <inheritdoc />
    public override void Complete(bool moreBatchesExpected)
    {
        base.Complete(moreBatchesExpected);
        _command = new TursoRelationalCommand(_commandDependencies, StoreCommand!.RelationalCommand);
        StoreCommand = new RawSqlCommand(_command, StoreCommand.ParameterValues);
        if (!moreBatchesExpected && CanCommitByItself())
        {
            _rowChecks = ResultSetMappings.Select(m => m != ResultSetMapping.NoResults).ToArray();
            SetRequiresTransaction(false);
        }
    }

    // A single row is one request already. Whatever could see or change the transaction of EF Core, or needs to know for
    // sure that nothing was saved before it tries again, keeps that transaction.
    private bool CanCommitByItself()
    {
        var context = Dependencies.CurrentContext.Context;
        return RequiresTransaction
            && ModificationCommands.Count > 1
            && _parts.TrueForAll(p => p.Statements == 1) // not with UseSqlReturningClause(false)
            && context.Database.AutoTransactionBehavior == AutoTransactionBehavior.WhenNeeded
            && context.Database.GetDbConnection() is TursoConnection { LocalPath: null }
            && Dependencies.Logger.Interceptors is var interceptors
            && interceptors?.Aggregate<IDbTransactionInterceptor>() is null
            && interceptors?.Aggregate<IDbCommandInterceptor>() is null
            && ExecutionStrategy.Current is null
            && !context.Database.CreateExecutionStrategy().RetriesOnFailure;
    }

    /// <inheritdoc />
    public override void Execute(IRelationalConnection connection)
    {
        if (TryCommitByItself(connection))
        {
            ExecuteCommand(connection);
            if (!_rowCheckFailed)
            {
                return;
            }

            _command!.RowChecks = null;
            using var transaction = connection.BeginTransaction();
            ExecuteCommand(connection);
            transaction.Commit();
            return;
        }

        ExecuteCommand(connection);
    }

    /// <inheritdoc />
    public override async Task ExecuteAsync(IRelationalConnection connection, CancellationToken cancellationToken = default)
    {
        if (TryCommitByItself(connection))
        {
            await ExecuteCommandAsync(connection, cancellationToken).ConfigureAwait(false);
            if (!_rowCheckFailed)
            {
                return;
            }

            _command!.RowChecks = null;
            var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using var _ = transaction.ConfigureAwait(false);
            await ExecuteCommandAsync(connection, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        await ExecuteCommandAsync(connection, cancellationToken).ConfigureAwait(false);
    }

    // The application can have opened a transaction, or this can be the last of several batches.
    private bool TryCommitByItself(IRelationalConnection connection)
    {
        _rowCheckFailed = false;
        _command!.RowChecks = connection.CurrentTransaction is null ? _rowChecks : null;
        return _command.RowChecks is not null;
    }

    /// <inheritdoc />
    protected override void Consume(RelationalDataReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _rowCheckFailed = reader.DbDataReader is TursoDataReader { RowCheckFailed: true };
        if (!_rowCheckFailed)
        {
            base.Consume(reader);
        }
    }

    /// <inheritdoc />
    protected override async Task ConsumeAsync(RelationalDataReader reader, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _rowCheckFailed = reader.DbDataReader is TursoDataReader { RowCheckFailed: true };
        if (!_rowCheckFailed)
        {
            await base.ConsumeAsync(reader, cancellationToken).ConfigureAwait(false);
        }
    }

    private void ExecuteCommand(IRelationalConnection connection)
    {
        try
        {
            base.Execute(connection);
        }
        catch (DbUpdateException ex) when (FindFailedCommand(ex) is { } command)
        {
            throw new DbUpdateException(ex.Message, ex.InnerException, command.Entries);
        }
    }

    private async Task ExecuteCommandAsync(IRelationalConnection connection, CancellationToken cancellationToken)
    {
        try
        {
            await base.ExecuteAsync(connection, cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (FindFailedCommand(ex) is { } command)
        {
            throw new DbUpdateException(ex.Message, ex.InnerException, command.Entries);
        }
    }

    // The base class blames every entity of the batch. The server says which statement failed, so only its entity is
    // reported. Null leaves the exception as it is: the server rejected the whole batch, or an interceptor changed the
    // number of statements and the position means nothing.
    private IReadOnlyModificationCommand? FindFailedCommand(DbUpdateException exception)
    {
        if (ModificationCommands.Count < 2
            || exception.InnerException is not TursoException { FailedStatement: var (index, count) }
            || count != _parts.Sum(p => p.Statements))
        {
            return null;
        }

        var command = 0;
        while (index >= _parts[command].Statements)
        {
            index -= _parts[command++].Statements;
        }

        return ModificationCommands[command];
    }

    private static long EstimateParameters(IReadOnlyModificationCommand modificationCommand)
    {
        long size = 0;
        foreach (var column in modificationCommand.ColumnModifications)
        {
            if (column.UseCurrentValueParameter)
            {
                size += ParameterOverhead + EstimateValue(column, column.Value);
            }

            if (column.UseOriginalValueParameter)
            {
                size += ParameterOverhead + EstimateValue(column, column.OriginalValue);
            }
        }

        return size;
    }

    // Only texts and BLOBs can be large. A converted value is measured after the conversion, except for an enum, which
    // is always short.
    private static long EstimateValue(IColumnModification column, object? value)
    {
        if (value is not null
            && column.TypeMapping?.Converter is { } converter
            && (converter.ProviderClrType == typeof(string) || converter.ProviderClrType == typeof(byte[]))
            && !(Nullable.GetUnderlyingType(converter.ModelClrType) ?? converter.ModelClrType).IsEnum)
        {
            value = converter.ConvertToProvider(value);
        }

        return value switch
        {
            string text => EstimateText(text),
            byte[] blob => (blob.Length + 2L) / 3 * 4,
            _ => 0,
        };
    }

    // In UTF-8 a character outside ASCII takes up to 3 bytes. The JSON writer escapes each half of a surrogate pair as
    // \uXXXX.
    private static long EstimateText(string text)
    {
        long size = 0;
        foreach (var c in text)
        {
            size += c < 0x80 ? 1 : char.IsSurrogate(c) ? 6 : 3;
        }

        return size;
    }
}
