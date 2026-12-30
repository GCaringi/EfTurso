using System.Collections;
using System.Data;
using System.Data.Common;

namespace EfTurso.Client;

/// <summary>
/// Collection of <see cref="TursoParameter"/>. Names are compared the way the command binds them: ordinal, after
/// removing one leading <c>@</c>, <c>:</c> or <c>$</c>, so <c>@id</c>, <c>:id</c> and <c>id</c> are the same
/// parameter. A parameter whose name duplicates one already in the collection is rejected.
/// </summary>
public sealed class TursoParameterCollection : DbParameterCollection
{
    private readonly List<TursoParameter> _parameters = new();

    public override int Count => _parameters.Count;

    /// <summary>The parameters, typed: the command reads them without casting every item.</summary>
    internal IReadOnlyList<TursoParameter> Items => _parameters;

    public override object SyncRoot => ((ICollection)_parameters).SyncRoot;

    /// <summary>The parameter at a position. A new one is refused if its name is already in the collection.</summary>
    public new TursoParameter this[int index]
    {
        get => _parameters[index];
        set => SetParameter(index, value);
    }

    /// <summary>The parameter with a name, whatever its prefix.</summary>
    /// <exception cref="IndexOutOfRangeException">There is no parameter with that name.</exception>
    public new TursoParameter this[string parameterName]
    {
        get => _parameters[RequireIndex(parameterName)];
        set => SetParameter(parameterName, value);
    }

    /// <summary>Adds a parameter and returns it.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A parameter with the same name is already in the collection.</exception>
    public TursoParameter Add(TursoParameter value)
    {
        ArgumentNullException.ThrowIfNull(value);
        EnsureUnique(value, ignoring: null);
        _parameters.Add(value);
        return value;
    }

    /// <summary>Adds a new parameter with the given name and value, and returns it.</summary>
    public TursoParameter AddWithValue(string parameterName, object? value)
        => Add(new TursoParameter(parameterName, value));

    /// <summary>
    /// Adds a new parameter with the given name and type, and returns it, so that its value can be set. To add a value
    /// use <see cref="AddWithValue"/>.
    /// </summary>
    /// <inheritdoc cref="TursoParameter(string?, DbType)" path="/exception"/>
    public TursoParameter Add(string parameterName, DbType dbType)
        => Add(new TursoParameter(parameterName, dbType));

    public override int Add(object value)
    {
        Add(Cast(value));
        return _parameters.Count - 1;
    }

    public override void AddRange(Array values)
    {
        ArgumentNullException.ThrowIfNull(values);

        // Validate everything first so a bad item leaves the collection unchanged.
        var pending = new List<TursoParameter>(values.Length);
        foreach (var value in values)
        {
            var parameter = Cast(value);
            EnsureUnique(parameter, ignoring: null, pending);
            pending.Add(parameter);
        }

        _parameters.AddRange(pending);
    }

    public override void Clear() => _parameters.Clear();

    public override bool Contains(object value) => value is TursoParameter p && _parameters.Contains(p);

    public override bool Contains(string value) => IndexOf(value) >= 0;

    public override void CopyTo(Array array, int index)
        => ((ICollection)_parameters).CopyTo(array, index);

    public override IEnumerator GetEnumerator() => _parameters.GetEnumerator();

    public override int IndexOf(object value) => value is TursoParameter p ? _parameters.IndexOf(p) : -1;

    public override int IndexOf(string parameterName)
    {
        var key = Key(parameterName);
        return _parameters.FindIndex(p => string.Equals(Key(p.ParameterName), key, StringComparison.Ordinal));
    }

    public override void Insert(int index, object value)
    {
        var parameter = Cast(value);
        EnsureUnique(parameter, ignoring: null);
        _parameters.Insert(index, parameter);
    }

    public override void Remove(object value) => _parameters.Remove(Cast(value));

    public override void RemoveAt(int index) => _parameters.RemoveAt(index);

    public override void RemoveAt(string parameterName) => _parameters.RemoveAt(RequireIndex(parameterName));

    protected override DbParameter GetParameter(int index)
        => this[index];

    protected override DbParameter GetParameter(string parameterName)
        => this[parameterName];

    protected override void SetParameter(int index, DbParameter value)
    {
        var parameter = Cast(value);
        if ((uint)index >= (uint)_parameters.Count)
        {
#pragma warning disable CA2201 // DbParameterCollection documents IndexOutOfRangeException for a bad index or name.
            throw new IndexOutOfRangeException($"Parameter index {index} is out of range (count {_parameters.Count}).");
#pragma warning restore CA2201
        }

        EnsureUnique(parameter, ignoring: _parameters[index]);
        _parameters[index] = parameter;
    }

    protected override void SetParameter(string parameterName, DbParameter value)
    {
        var parameter = Cast(value);
        var index = RequireIndex(parameterName);
        EnsureUnique(parameter, ignoring: _parameters[index]);
        _parameters[index] = parameter;
    }

    private static TursoParameter Cast(object? value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value as TursoParameter
            ?? throw new InvalidCastException(
                $"The collection only holds {nameof(TursoParameter)}, not {value.GetType().FullName}.");
    }

    private int RequireIndex(string parameterName)
    {
        var index = IndexOf(parameterName);
#pragma warning disable CA2201 // DbParameterCollection documents IndexOutOfRangeException for a bad index or name.
        return index >= 0
            ? index
            : throw new IndexOutOfRangeException($"The collection has no parameter named '{parameterName}'.");
#pragma warning restore CA2201
    }

    // Same rule as TursoCommand.NormalizeName, without throwing: an empty name is allowed here (the command rejects it
    // when it runs) and never counts as a duplicate.
    private static string Key(string? parameterName)
        => string.IsNullOrEmpty(parameterName) ? string.Empty
            : parameterName[0] is '@' or ':' or '$' ? parameterName[1..] : parameterName;

    private void EnsureUnique(TursoParameter candidate, TursoParameter? ignoring, List<TursoParameter>? pending = null)
    {
        var key = Key(candidate.ParameterName);
        if (key.Length == 0)
        {
            return;
        }

        bool Same(TursoParameter p) => !ReferenceEquals(p, ignoring)
            && string.Equals(Key(p.ParameterName), key, StringComparison.Ordinal);

        if (_parameters.Any(Same) || (pending?.Any(Same) ?? false))
        {
            throw new ArgumentException(
                $"The collection already has a parameter named '{key}' ('{candidate.ParameterName}' and its @, : and $ forms are the same parameter).",
                nameof(candidate));
        }
    }
}
