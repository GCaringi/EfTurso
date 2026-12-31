// EF1001 is suppressed in this file on purpose: it derives from the internal Sqlite SQL generator
// (see TursoQueryTranslationPostprocessor for the rationale, #22).
#pragma warning disable EF1001

using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Sqlite.Query.Internal;

#if TURSO_DATABASE
namespace EfTurso.Database.Query.Internal;
#else
namespace EfTurso.Query.Internal;
#endif

/// <summary>
/// SQL generator for Turso Cloud.
/// </summary>
/// <remarks>
/// For decimal aggregates the Sqlite provider emits the CLR-backed aggregate functions <c>ef_sum</c>,
/// <c>ef_avg</c>, <c>ef_min</c> and <c>ef_max</c>, which <c>Microsoft.Data.Sqlite</c> registers on the
/// local connection. A Turso Cloud database has no user-defined functions, so they are written as the
/// built-in aggregate over <c>CAST(operand AS REAL)</c> (decimals are stored as TEXT, the cast restores
/// numeric semantics), the same approach the scalar <c>ef_*</c> helpers use in
/// <see cref="TursoDecimalFunctionRewriter" />. With exact decimals the functions exist, and stay.
/// </remarks>
public class TursoQuerySqlGenerator : SqliteQuerySqlGenerator
{
    private static readonly Dictionary<string, string> AggregateFunctions = new(StringComparer.Ordinal)
    {
        ["ef_sum"] = "SUM",
        ["ef_avg"] = "AVG",
        ["ef_min"] = "MIN",
        ["ef_max"] = "MAX"
    };

    private readonly bool _exactDecimals;

    /// <summary>
    /// This is an internal API that supports the EfTurso infrastructure and not
    /// subject to the same compatibility standards as public APIs.
    /// </summary>
    public TursoQuerySqlGenerator(QuerySqlGeneratorDependencies dependencies)
        : base(dependencies)
    {
    }

    /// <summary>
    /// This is an internal API that supports the EfTurso infrastructure and not
    /// subject to the same compatibility standards as public APIs.
    /// </summary>
    public TursoQuerySqlGenerator(QuerySqlGeneratorDependencies dependencies, bool exactDecimals)
        : base(dependencies)
        => _exactDecimals = exactDecimals;

    /// <inheritdoc />
    protected override Expression VisitSqlFunction(SqlFunctionExpression sqlFunctionExpression)
    {
        if (!_exactDecimals
            && AggregateFunctions.TryGetValue(sqlFunctionExpression.Name, out var builtIn)
            && sqlFunctionExpression.Arguments is { Count: 1 } arguments)
        {
            // An aggregate over DISTINCT operands arrives as DistinctExpression: the cast goes inside it.
            var (distinct, operand) = arguments[0] is DistinctExpression d
                ? ("DISTINCT ", d.Operand)
                : (string.Empty, arguments[0]);

            Sql.Append(builtIn).Append("(").Append(distinct).Append("CAST(");
            Visit(operand);
            Sql.Append(" AS REAL))");

            return sqlFunctionExpression;
        }

        return base.VisitSqlFunction(sqlFunctionExpression);
    }
}
