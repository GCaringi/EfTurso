using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;

namespace EfTurso.Client;

/// <summary>One statement of a <see cref="TursoBatch" />.</summary>
public sealed class TursoBatchCommand : DbBatchCommand
{
    private readonly TursoParameterCollection _parameters = new();
    private string? _commandText;
    private CommandType _commandType = CommandType.Text;

    /// <summary>Creates an empty batch command.</summary>
    public TursoBatchCommand()
    {
    }

    /// <summary>Creates a batch command with its SQL.</summary>
    public TursoBatchCommand(string commandText)
    {
        CommandText = commandText;
    }

    /// <summary>The SQL of the statement.</summary>
    [AllowNull]
    public override string CommandText
    {
        get => _commandText ?? string.Empty;
        set => _commandText = value;
    }

    /// <summary>Only <see cref="System.Data.CommandType.Text" /> is supported, as for <see cref="TursoCommand" />.</summary>
    /// <exception cref="ArgumentException">The value is not <see cref="System.Data.CommandType.Text" />.</exception>
    public override CommandType CommandType
    {
        get => _commandType;
        set
        {
            if (value != CommandType.Text)
            {
                throw new ArgumentException(
                    $"CommandType.{value} is not supported by Turso; only CommandType.Text is.", nameof(value));
            }

            _commandType = value;
        }
    }

    /// <summary>Rows affected by this statement, set when the batch has run (-1 before).</summary>
    public override int RecordsAffected => RecordsAffectedValue;

    internal int RecordsAffectedValue { get; set; } = -1;

    /// <summary>The parameters of the statement.</summary>
    public new TursoParameterCollection Parameters => _parameters;

    /// <inheritdoc />
    protected override DbParameterCollection DbParameterCollection => _parameters;

    /// <inheritdoc />
    public override bool CanCreateParameter => true;

    /// <inheritdoc />
    public override DbParameter CreateParameter() => new TursoParameter();
}

/// <summary>The statements of a <see cref="TursoBatch" />.</summary>
public sealed class TursoBatchCommandCollection : DbBatchCommandCollection
{
    private readonly List<DbBatchCommand> _commands = [];

    /// <inheritdoc />
    public override int Count => _commands.Count;

    /// <inheritdoc />
    public override bool IsReadOnly => false;

    /// <inheritdoc />
    public override void Add(DbBatchCommand item) => _commands.Add(Check(item));

    /// <inheritdoc />
    public override void Clear() => _commands.Clear();

    /// <inheritdoc />
    public override bool Contains(DbBatchCommand item) => _commands.Contains(item);

    /// <inheritdoc />
    public override void CopyTo(DbBatchCommand[] array, int arrayIndex) => _commands.CopyTo(array, arrayIndex);

    /// <inheritdoc />
    public override IEnumerator<DbBatchCommand> GetEnumerator() => _commands.GetEnumerator();

    /// <inheritdoc />
    public override int IndexOf(DbBatchCommand item) => _commands.IndexOf(item);

    /// <inheritdoc />
    public override void Insert(int index, DbBatchCommand item) => _commands.Insert(index, Check(item));

    /// <inheritdoc />
    public override bool Remove(DbBatchCommand item) => _commands.Remove(item);

    /// <inheritdoc />
    public override void RemoveAt(int index) => _commands.RemoveAt(index);

    /// <inheritdoc />
    protected override DbBatchCommand GetBatchCommand(int index) => _commands[index];

    /// <inheritdoc />
    protected override void SetBatchCommand(int index, DbBatchCommand batchCommand) => _commands[index] = Check(batchCommand);

    // Only this provider's commands can run: fail when one is added, not when the batch executes.
    private static TursoBatchCommand Check(DbBatchCommand item)
        => item as TursoBatchCommand
            ?? throw new ArgumentException($"Only {nameof(TursoBatchCommand)} can be added to a Turso batch.", nameof(item));

    internal IEnumerable<TursoBatchCommand> Typed => _commands.Cast<TursoBatchCommand>();

}
