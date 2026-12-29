using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;

#if TURSO_DATABASE
namespace EfTurso.Database.Query.Internal;
#else
namespace EfTurso.Query.Internal;
#endif

/// <summary>
/// Rewrites the <c>ef_*</c> decimal helper functions into inline <c>CAST(operand AS REAL)</c> SQL.
/// </summary>
/// <remarks>
/// The SQLite provider translates decimal comparisons and arithmetic into calls to the custom SQLite
/// functions <c>ef_compare</c>, <c>ef_add</c>, <c>ef_divide</c>, <c>ef_multiply</c>, <c>ef_negate</c> and
/// <c>ef_mod</c>, which <c>Microsoft.Data.Sqlite</c> registers on the local connection at open time. They
/// cannot exist on a remote Turso Cloud database (there is no hook to register user-defined functions),
/// so they are rewritten here (decimals are stored as TEXT; casting to REAL restores numeric
/// comparison and arithmetic). The aggregates <c>ef_sum</c>, <c>ef_avg</c>, <c>ef_min</c> and
/// <c>ef_max</c> are written by <see cref="TursoQuerySqlGenerator" />. The collation <c>EF_DECIMAL</c>, which the
/// SQLite provider puts on every decimal it orders by, is registered in the same way and is rewritten here too (#243).
///
/// This is a single bottom-up pass over the whole query tree, run once by
/// <see cref="TursoQueryTranslationPostprocessor" />: every node is visited once (linear cost), and
/// because it visits every node type through <c>VisitChildren</c>, an <c>ef_*</c> function nested in a
/// CASE, IN, subquery, join or projection is rewritten too.
/// </remarks>
internal sealed class TursoDecimalFunctionRewriter(ISqlExpressionFactory factory, IRelationalTypeMappingSource typeMappingSource)
    : ExpressionVisitor
{
    // The cast needs an explicit REAL mapping: at this stage it would otherwise inherit the TEXT
    // mapping of the decimal expression around it and become CAST(x AS TEXT).
    private readonly RelationalTypeMapping _realMapping = typeMappingSource.FindMapping(typeof(double))
        ?? throw new InvalidOperationException("No type mapping for double.");

    // Rewritten arithmetic nodes (their SQL value is a REAL), by reference. Equality needs them to know
    // when the other operand, a TEXT decimal, must be cast to REAL as well.
    private readonly HashSet<SqlExpression> _realArithmetic = new(ReferenceEqualityComparer.Instance);

    protected override Expression VisitExtension(Expression node)
    {
        // EF forbids VisitChildren on a shaped query: visit its SQL query manually (the shaper has no SQL).
        if (node is ShapedQueryExpression shapedQuery)
        {
            return shapedQuery.UpdateQueryExpression(Visit(shapedQuery.QueryExpression));
        }

        // Children first, so the operands handed to the rewrite below are already rewritten.
        var visited = base.VisitExtension(node);

        var rewritten = Rewrite(visited);

        if (rewritten is SqlExpression sql && !ReferenceEquals(rewritten, visited) && IsArithmetic(visited))
        {
            _realArithmetic.Add(sql);
        }

        return rewritten;
    }

    private static bool IsArithmetic(Expression node)
        => node is SqlFunctionExpression { Name: "ef_add" or "ef_divide" or "ef_multiply" or "ef_mod" or "ef_negate" };

    private Expression Rewrite(Expression visited)
    {
        return visited switch
        {
            // Equality does not go through ef_compare: SQLite compares a REAL with a TEXT as different
            // values, so `a * b = 10.0` would never match. When one side is a rewritten arithmetic
            // expression (REAL), cast the other side to REAL too.
            SqlBinaryExpression
            {
                OperatorType: ExpressionType.Equal or ExpressionType.NotEqual,
                Left: var left,
                Right: var right
            } equality when _realArithmetic.Contains(left) != _realArithmetic.Contains(right)
                => Required(
                    factory.MakeBinary(
                        equality.OperatorType,
                        _realArithmetic.Contains(left) ? left : ToReal(left),
                        _realArithmetic.Contains(right) ? right : ToReal(right),
                        equality.TypeMapping,
                        equality),
                    equality.OperatorType.ToString()),

            // ef_compare(left, right) <op> 0  =>  CAST(left AS REAL) <op> CAST(right AS REAL)
            SqlBinaryExpression
            {
                OperatorType: ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual
                    or ExpressionType.LessThan or ExpressionType.LessThanOrEqual,
                Right: SqlConstantExpression { Value: 0 },
                Left: SqlFunctionExpression { Name: "ef_compare", Arguments: { Count: 2 } compareArguments }
            } comparison => MakeComparison(comparison.OperatorType, compareArguments[0], compareArguments[1]),

            SqlFunctionExpression { Name: "ef_add", Arguments: { Count: 2 } a } f
                => MakeArithmetic(ExpressionType.Add, f, a[0], a[1]),
            SqlFunctionExpression { Name: "ef_divide", Arguments: { Count: 2 } a } f
                => MakeArithmetic(ExpressionType.Divide, f, a[0], a[1]),
            SqlFunctionExpression { Name: "ef_multiply", Arguments: { Count: 2 } a } f
                => MakeArithmetic(ExpressionType.Multiply, f, a[0], a[1]),

            // SQLite's % truncates both operands to integers (5.5 % 2 = 1), so it is wrong for fractional
            // decimals. mod(x, y) is the C fmod: 5.5 -> 1.5, sign of the dividend, like decimal % in C#.
            SqlFunctionExpression { Name: "ef_mod", Arguments: { Count: 2 } a } f
                => factory.Function(
                    "mod",
                    [ToReal(a[0]), ToReal(a[1])],
                    nullable: true,
                    argumentsPropagateNullability: [true, true],
                    f.Type,
                    f.TypeMapping),

            SqlFunctionExpression { Name: "ef_negate", Arguments: { Count: 1 } a } f
                => Required(
                    factory.MakeUnary(ExpressionType.Negate, ToReal(a[0]), f.Type, f.TypeMapping, f),
                    "negation"),

            // ORDER BY x COLLATE EF_DECIMAL  =>  ORDER BY CAST(x AS REAL)
            CollateExpression { Collation: "EF_DECIMAL", Operand: var operand }
                => _realArithmetic.Contains(operand) ? operand : ToReal(operand),

            _ => visited
        };
    }

    private SqlExpression MakeComparison(ExpressionType operatorType, SqlExpression left, SqlExpression right)
        => operatorType switch
        {
            ExpressionType.GreaterThan => factory.GreaterThan(ToReal(left), ToReal(right)),
            ExpressionType.GreaterThanOrEqual => factory.GreaterThanOrEqual(ToReal(left), ToReal(right)),
            ExpressionType.LessThan => factory.LessThan(ToReal(left), ToReal(right)),
            ExpressionType.LessThanOrEqual => factory.LessThanOrEqual(ToReal(left), ToReal(right)),
            _ => throw new InvalidOperationException($"Unexpected comparison operator '{operatorType}'.")
        };

    private SqlExpression MakeArithmetic(
        ExpressionType operatorType,
        SqlFunctionExpression function,
        SqlExpression left,
        SqlExpression right)
        => Required(
            factory.MakeBinary(operatorType, ToReal(left), ToReal(right), function.TypeMapping, function),
            operatorType.ToString());

    // The factory returns null when it cannot build the node; fail loudly instead of passing null on.
    private static SqlExpression Required(SqlExpression? expression, string description)
        => expression ?? throw new InvalidOperationException($"Could not rewrite the decimal {description} expression for Turso.");

    private SqlExpression ToReal(SqlExpression operand)
        => factory.Convert(operand, typeof(double), _realMapping);
}
