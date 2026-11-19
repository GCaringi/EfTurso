// EF1001 is suppressed in this file on purpose: the provider reuses internal types of
// Microsoft.EntityFrameworkCore.Sqlite (the whole Sqlite translation and migrations layer) instead of
// copying them. The suppression is limited to this file, so a new EF1001 anywhere else stays visible.
// The dependency is pinned to a version range (EfCoreVersion in EfTurso.csproj) and the weekly
// "EF Core latest patch" workflow plus the service parity test catch upstream changes (#22).
#pragma warning disable EF1001

using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Sqlite.Query.Internal;

namespace EfTurso.Query.Internal;

/// <summary>
/// SQL-translating visitor for Turso Cloud.
/// </summary>
/// <remarks>
/// The SQLite provider translates decimal comparisons and arithmetic into calls to the custom
/// SQLite functions <c>ef_compare</c>, <c>ef_add</c>, <c>ef_divide</c>, <c>ef_multiply</c>,
/// <c>ef_negate</c> and <c>ef_mod</c> (the last one becomes the built-in <c>mod()</c>), which <c>Microsoft.Data.Sqlite</c> registers on the local
/// connection at open time. Those functions cannot exist on a remote Turso Cloud database (there is
/// no hook to register user-defined functions), so any <c>ef_*</c> function emitted by the inherited
/// Sqlite translation is rewritten into equivalent inline SQL using <c>CAST(operand AS REAL)</c>
/// (decimal columns are stored as TEXT; casting to REAL restores numeric comparison/arithmetic
/// semantics).
/// </remarks>
public class TursoSqlTranslatingExpressionVisitor : SqliteSqlTranslatingExpressionVisitor
{
    private readonly RelationalSqlTranslatingExpressionVisitorDependencies _dependencies;

    /// <summary>
    /// This is an internal API that supports the EfTurso infrastructure and not
    /// subject to the same compatibility standards as public APIs.
    /// </summary>
    public TursoSqlTranslatingExpressionVisitor(
        RelationalSqlTranslatingExpressionVisitorDependencies dependencies,
        QueryCompilationContext queryCompilationContext,
        QueryableMethodTranslatingExpressionVisitor queryableMethodTranslatingExpressionVisitor)
        : base(dependencies, queryCompilationContext, queryableMethodTranslatingExpressionVisitor)
        => _dependencies = dependencies;

    /// <inheritdoc />
    protected override Expression VisitUnary(UnaryExpression unaryExpression)
    {
        var visited = base.VisitUnary(unaryExpression);

        return visited is SqlExpression sql
            ? new DecimalFunctionRewriter(_dependencies.SqlExpressionFactory).Visit(sql)
            : visited;
    }

    /// <inheritdoc />
    protected override Expression VisitBinary(BinaryExpression binaryExpression)
    {
        var visited = base.VisitBinary(binaryExpression);

        return visited is SqlExpression sql
            ? new DecimalFunctionRewriter(_dependencies.SqlExpressionFactory).Visit(sql)
            : visited;
    }

    /// <summary>
    /// Rewrites <c>ef_*</c> decimal helper functions into inline <c>CAST(operand AS REAL)</c>
    /// expressions. See <see cref="TursoSqlTranslatingExpressionVisitor" />.
    /// </summary>
    private sealed class DecimalFunctionRewriter : SqlExpressionVisitor
    {
        private readonly ISqlExpressionFactory _factory;

        public DecimalFunctionRewriter(ISqlExpressionFactory factory)
            => _factory = factory;

        protected override Expression VisitSqlBinary(SqlBinaryExpression binaryExpression)
        {
            // ef_compare(left, right) <op> 0  =>  CAST(left AS REAL) <op> CAST(right AS REAL)
            if (binaryExpression.OperatorType is ExpressionType.GreaterThan
                    or ExpressionType.GreaterThanOrEqual
                    or ExpressionType.LessThan
                    or ExpressionType.LessThanOrEqual
                && binaryExpression.Right is SqlConstantExpression { Value: 0 }
                && binaryExpression.Left is SqlFunctionExpression { Name: "ef_compare", Arguments: { Count: 2 } compareArguments })
            {
                return MakeComparison(binaryExpression.OperatorType, compareArguments[0], compareArguments[1]);
            }

            var left = VisitSql(binaryExpression.Left);
            var right = VisitSql(binaryExpression.Right);

            return left != binaryExpression.Left || right != binaryExpression.Right
                ? binaryExpression.Update(left, right)
                : binaryExpression;
        }

        protected override Expression VisitSqlUnary(SqlUnaryExpression unaryExpression)
        {
            var operand = VisitSql(unaryExpression.Operand);

            return operand != unaryExpression.Operand
                ? unaryExpression.Update(operand)
                : unaryExpression;
        }

        protected override Expression VisitSqlFunction(SqlFunctionExpression functionExpression)
        {
            // Arguments is null for functions without an argument list (for example niladic ones).
            IReadOnlyList<SqlExpression> functionArguments = functionExpression.Arguments ?? [];

            switch (functionExpression.Name)
            {
                case "ef_add" when functionArguments.Count == 2:
                    return MakeArithmetic(
                        ExpressionType.Add,
                        functionExpression,
                        VisitArg(0),
                        VisitArg(1));

                case "ef_divide" when functionArguments.Count == 2:
                    return MakeArithmetic(
                        ExpressionType.Divide,
                        functionExpression,
                        VisitArg(0),
                        VisitArg(1));

                case "ef_multiply" when functionArguments.Count == 2:
                    return MakeArithmetic(
                        ExpressionType.Multiply,
                        functionExpression,
                        VisitArg(0),
                        VisitArg(1));

                case "ef_mod" when functionArguments.Count == 2:
                    // SQLite's % operator truncates both operands to integers (5.5 % 2 = 1), so it is wrong
                    // for fractional decimals. mod(x, y) is the C fmod: 5.5 -> 1.5, sign of the dividend,
                    // like decimal % in C#.
                    return _factory.Function(
                        "mod",
                        [ToReal(VisitArg(0)), ToReal(VisitArg(1))],
                        nullable: true,
                        argumentsPropagateNullability: [true, true],
                        functionExpression.Type,
                        functionExpression.TypeMapping);

                case "ef_negate" when functionArguments.Count == 1:
                    return Required(
                        _factory.MakeUnary(
                            ExpressionType.Negate,
                            ToReal(VisitArg(0)),
                            functionExpression.Type,
                            functionExpression.TypeMapping,
                            functionExpression),
                        "negation");

                default:
                    var arguments = functionArguments
                        .Select(VisitSql)
                        .ToList();

                    return arguments.SequenceEqual(functionArguments)
                        ? functionExpression
                        : functionExpression.Update(functionExpression.Instance, arguments);

                    SqlExpression VisitArg(int index)
                        => VisitSql(functionArguments[index]);
            }
        }

        // -- Leaf and non-decimal node types: return the node unchanged. --------------------------

        protected override Expression VisitSqlConstant(SqlConstantExpression sqlConstantExpression)
            => sqlConstantExpression;

        protected override Expression VisitColumn(ColumnExpression columnExpression)
            => columnExpression;

        protected override Expression VisitSqlParameter(SqlParameterExpression sqlParameterExpression)
            => sqlParameterExpression;

        protected override Expression VisitSqlFragment(SqlFragmentExpression sqlFragmentExpression)
            => sqlFragmentExpression;

        protected override Expression VisitSelect(SelectExpression selectExpression)
            => selectExpression;

        protected override Expression VisitProjection(ProjectionExpression projectionExpression)
            => projectionExpression;

        protected override Expression VisitTable(TableExpression tableExpression)
            => tableExpression;

        protected override Expression VisitTableValuedFunction(TableValuedFunctionExpression tableValuedFunctionExpression)
            => tableValuedFunctionExpression;

        protected override Expression VisitFromSql(FromSqlExpression fromSqlExpression)
            => fromSqlExpression;

        protected override Expression VisitOrdering(OrderingExpression orderingExpression)
            => orderingExpression;

        protected override Expression VisitRowNumber(RowNumberExpression rowNumberExpression)
            => rowNumberExpression;

        protected override Expression VisitIn(InExpression inExpression)
            => inExpression;

        protected override Expression VisitLike(LikeExpression likeExpression)
            => likeExpression;

        protected override Expression VisitExists(ExistsExpression existsExpression)
            => existsExpression;

        protected override Expression VisitScalarSubquery(ScalarSubqueryExpression scalarSubqueryExpression)
            => scalarSubqueryExpression;

        protected override Expression VisitCollate(CollateExpression collateExpression)
            => collateExpression;

        protected override Expression VisitRowValue(RowValueExpression rowValueExpression)
            => rowValueExpression;

        protected override Expression VisitCase(CaseExpression caseExpression)
            => caseExpression;

        protected override Expression VisitJsonScalar(JsonScalarExpression jsonScalarExpression)
            => jsonScalarExpression;

        protected override Expression VisitAtTimeZone(AtTimeZoneExpression atTimeZoneExpression)
            => atTimeZoneExpression;

        protected override Expression VisitValues(ValuesExpression valuesExpression)
            => valuesExpression;

        protected override Expression VisitUnion(UnionExpression unionExpression)
            => unionExpression;

        protected override Expression VisitExcept(ExceptExpression exceptExpression)
            => exceptExpression;

        protected override Expression VisitIntersect(IntersectExpression intersectExpression)
            => intersectExpression;

        protected override Expression VisitDistinct(DistinctExpression distinctExpression)
            => distinctExpression;

        protected override Expression VisitCrossJoin(CrossJoinExpression crossJoinExpression)
            => crossJoinExpression;

        protected override Expression VisitInnerJoin(InnerJoinExpression innerJoinExpression)
            => innerJoinExpression;

        protected override Expression VisitLeftJoin(LeftJoinExpression leftJoinExpression)
            => leftJoinExpression;

        protected override Expression VisitRightJoin(RightJoinExpression rightJoinExpression)
            => rightJoinExpression;

        protected override Expression VisitCrossApply(CrossApplyExpression crossApplyExpression)
            => crossApplyExpression;

        protected override Expression VisitOuterApply(OuterApplyExpression outerApplyExpression)
            => outerApplyExpression;

        protected override Expression VisitDelete(DeleteExpression deleteExpression)
            => deleteExpression;

        protected override Expression VisitUpdate(UpdateExpression updateExpression)
            => updateExpression;

        private SqlExpression MakeComparison(ExpressionType operatorType, SqlExpression left, SqlExpression right)
            => operatorType switch
            {
                ExpressionType.GreaterThan => _factory.GreaterThan(ToReal(left), ToReal(right)),
                ExpressionType.GreaterThanOrEqual => _factory.GreaterThanOrEqual(ToReal(left), ToReal(right)),
                ExpressionType.LessThan => _factory.LessThan(ToReal(left), ToReal(right)),
                ExpressionType.LessThanOrEqual => _factory.LessThanOrEqual(ToReal(left), ToReal(right)),
                _ => throw new InvalidOperationException($"Unexpected comparison operator '{operatorType}'.")
            };

        private SqlExpression MakeArithmetic(
            ExpressionType operatorType,
            SqlFunctionExpression function,
            SqlExpression left,
            SqlExpression right)
            => Required(
                _factory.MakeBinary(
                    operatorType,
                    ToReal(left),
                    ToReal(right),
                    function.TypeMapping,
                    function),
                operatorType.ToString());

        // The factory returns null when it cannot build the node; fail loudly instead of passing null on.
        private static SqlExpression Required(SqlExpression? expression, string description)
            => expression ?? throw new InvalidOperationException($"Could not rewrite the decimal {description} expression for Turso.");

        private SqlExpression VisitSql(SqlExpression expression)
            => (SqlExpression?)Visit(expression)
               ?? throw new InvalidOperationException("Visiting a SQL expression returned null.");

        private SqlExpression ToReal(SqlExpression operand)
            => _factory.Convert(operand, typeof(double));
    }
}
