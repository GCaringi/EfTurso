using System.Data.Common;
using System.Globalization;
using System.Runtime.CompilerServices;

#if TURSO_DATABASE
namespace EfTurso.Database.Infrastructure;
#else
namespace EfTurso.Infrastructure;
#endif

/// <summary>
/// The functions on <see cref="decimal"/> that the Sqlite provider of EF Core writes in its SQL, for
/// <see cref="TursoDbContextOptionsBuilder.UseExactDecimals"/> (#280). They give the results of C#, with 28 digits.
/// </summary>
internal static class DecimalFunctions
{
    // The connections that have them. One given by the application can be shared by several contexts, and an engine refuses to
    // replace a function while a statement runs.
    private static readonly ConditionalWeakTable<DbConnection, object> Registered = [];

    /// <exception cref="NotSupportedException">The connection is to a server.</exception>
    internal static void Register(DbConnection connection)
    {
        if (connection is not TursoConnection turso || Registered.TryGetValue(turso, out _))
        {
            return;
        }

        try
        {
            Create(turso);
        }
        catch (NotSupportedException e)
        {
            throw new NotSupportedException(
                "UseExactDecimals works only on a local file ('Data Source=app.db'): it computes with C# code, which a server cannot "
                + "call. Remove it for a server, where queries compute decimals as doubles, with about 15 significant digits.",
                e);
        }

        Registered.AddOrUpdate(turso, turso.GetType());
    }

    private static void Create(TursoConnection connection)
    {
        connection.CreateFunction("ef_add", (decimal? left, decimal? right) => left + right, isDeterministic: true);
        connection.CreateFunction("ef_multiply", (decimal? left, decimal? right) => left * right, isDeterministic: true);
        connection.CreateFunction("ef_negate", (decimal? value) => -value, isDeterministic: true);

        // NULL for a division by zero, like the operators of SQL.
        connection.CreateFunction("ef_divide", (decimal? left, decimal? right) => right == 0m ? null : left / right, isDeterministic: true);
        connection.CreateFunction("ef_mod", (decimal? left, decimal? right) => right == 0m ? null : left % right, isDeterministic: true);
        connection.CreateFunction(
            "ef_compare",
            (decimal? left, decimal? right) => left is { } l && right is { } r ? decimal.Compare(l, r) : (int?)null,
            isDeterministic: true);

        // They skip NULL, and are NULL for a group without values.
        connection.CreateAggregate("ef_sum", (decimal?)null, (decimal? sum, decimal? value) => value is null ? sum : (sum ?? 0m) + value);
        connection.CreateAggregate("ef_min", (decimal?)null, (decimal? min, decimal? value) => min is null || value < min ? value ?? min : min);
        connection.CreateAggregate("ef_max", (decimal?)null, (decimal? max, decimal? value) => max is null || value > max ? value ?? max : max);
        connection.CreateAggregate(
            "ef_avg",
            (Sum: 0m, Count: 0L),
            ((decimal Sum, long Count) total, decimal? value) => value is { } v ? (total.Sum + v, total.Count + 1) : total,
            total => total.Count == 0 ? (decimal?)null : total.Sum / total.Count);

        connection.CreateCollation("EF_DECIMAL", (left, right) => decimal.Compare(Parse(left), Parse(right)));
    }

    private static decimal Parse(string value) => decimal.Parse(value, NumberStyles.Number, CultureInfo.InvariantCulture);
}
