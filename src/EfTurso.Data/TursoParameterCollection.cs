using System.Collections;
using System.Data.Common;

namespace EfTurso.Data;

/// <summary>
/// Collection of <see cref="TursoParameter"/>.
/// </summary>
public sealed class TursoParameterCollection : DbParameterCollection
{
    private readonly List<TursoParameter> _parameters = new();

    public override int Count => _parameters.Count;

    /// <summary>The parameters, typed: the command reads them without casting every item.</summary>
    internal IReadOnlyList<TursoParameter> Items => _parameters;

    public override object SyncRoot => ((ICollection)_parameters).SyncRoot;

    public override int Add(object value)
    {
        var param = (TursoParameter)value;
        _parameters.Add(param);
        return _parameters.Count - 1;
    }

    public override void AddRange(Array values)
    {
        foreach (var value in values)
        {
            _parameters.Add((TursoParameter)value);
        }
    }

    public override void Clear() => _parameters.Clear();

    public override bool Contains(object value) => _parameters.Contains((TursoParameter)value);

    public override bool Contains(string value) => _parameters.Any(p => p.ParameterName == value);

    public override void CopyTo(Array array, int index)
        => ((ICollection)_parameters).CopyTo(array, index);

    public override IEnumerator GetEnumerator() => _parameters.GetEnumerator();

    public override int IndexOf(object value) => _parameters.IndexOf((TursoParameter)value);

    public override int IndexOf(string parameterName)
        => _parameters.FindIndex(p => p.ParameterName == parameterName);

    public override void Insert(int index, object value)
        => _parameters.Insert(index, (TursoParameter)value);

    public override void Remove(object value) => _parameters.Remove((TursoParameter)value);

    public override void RemoveAt(int index) => _parameters.RemoveAt(index);

    public override void RemoveAt(string parameterName)
    {
        var idx = IndexOf(parameterName);
        if (idx >= 0)
        {
            _parameters.RemoveAt(idx);
        }
    }

    protected override DbParameter GetParameter(int index)
        => _parameters[index];

    protected override DbParameter GetParameter(string parameterName)
        => _parameters.First(p => p.ParameterName == parameterName);

    protected override void SetParameter(int index, DbParameter value)
        => _parameters[index] = (TursoParameter)value;

    protected override void SetParameter(string parameterName, DbParameter value)
    {
        var idx = IndexOf(parameterName);
        if (idx >= 0)
        {
            _parameters[idx] = (TursoParameter)value;
        }
    }
}
