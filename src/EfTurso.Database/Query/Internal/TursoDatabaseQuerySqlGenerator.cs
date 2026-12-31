using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

namespace EfTurso.Database.Query.Internal;

/// <summary>
/// SQL generator for the engine written in Rust.
/// </summary>
/// <remarks>
/// The engine counts the rows of a <c>LIMIT</c> down in the place where it keeps the value of the parameter (seen in
/// 0.8.3). A subquery that runs once per outer row finds the limit already used up from the second row on, and returns
/// nothing, without an error. <c>LIMIT (SELECT @p)</c> gives it a copy each time.
/// <para>
/// It also loses groups, without an error, when a subquery in <c>HAVING</c> uses the key of the group and the key is
/// nowhere else in the query (seen in 0.8.3, gone in 0.9.0-pre.10). A condition on the key that is always true keeps them.
/// </para>
/// </remarks>
internal sealed class TursoDatabaseQuerySqlGenerator(QuerySqlGeneratorDependencies dependencies, bool exactDecimals)
    : TursoQuerySqlGenerator(dependencies, exactDecimals)
{
    private SelectExpression? _groupedSelect;

    /// <inheritdoc />
    protected override Expression VisitSelect(SelectExpression selectExpression)
    {
        var outer = _groupedSelect;
        _groupedSelect = selectExpression is { Having: { } having, GroupBy.Count: > 0 } && SubqueryFinder.IsIn(having) ? selectExpression : null;
        try
        {
            return base.VisitSelect(selectExpression);
        }
        finally
        {
            _groupedSelect = outer;
        }
    }

    /// <inheritdoc />
    [return: NotNullIfNotNull(nameof(node))]
    public override Expression? Visit(Expression? node)
    {
        if (node is null || _groupedSelect is not { } select || !ReferenceEquals(node, select.Having))
        {
            return base.Visit(node);
        }

        foreach (var key in select.GroupBy)
        {
            Sql.Append("(");
            base.Visit(key);
            Sql.Append(" IS NULL OR ");
            base.Visit(key);
            Sql.Append(" IS NOT NULL) AND ");
        }

        Sql.Append("(");
        base.Visit(node);
        Sql.Append(")");
        return node;
    }

    private sealed class SubqueryFinder : ExpressionVisitor
    {
        private bool _found;

        public static bool IsIn(Expression expression)
        {
            var finder = new SubqueryFinder();
            finder.Visit(expression);
            return finder._found;
        }

        public override Expression? Visit(Expression? node)
        {
            _found |= node is SelectExpression;
            return _found ? node : base.Visit(node);
        }
    }

    /// <inheritdoc />
    protected override void GenerateLimitOffset(SelectExpression selectExpression)
    {
        if (selectExpression.Limit is null && selectExpression.Offset is null)
        {
            return;
        }

        Sql.AppendLine().Append("LIMIT ");
        if (selectExpression.Limit is { } limit)
        {
            VisitCopy(limit);
        }
        else
        {
            Sql.Append("-1");
        }

        if (selectExpression.Offset is { } offset)
        {
            Sql.Append(" OFFSET ");
            VisitCopy(offset);
        }
    }

    private void VisitCopy(Expression value)
    {
        if (value is SqlConstantExpression)
        {
            Visit(value);
            return;
        }

        Sql.Append("(SELECT ");
        Visit(value);
        Sql.Append(")");
    }
}

/// <summary>Creates <see cref="TursoDatabaseQuerySqlGenerator"/> instances.</summary>
internal sealed class TursoDatabaseQuerySqlGeneratorFactory(QuerySqlGeneratorDependencies dependencies, TursoSingletonOptions options)
    : IQuerySqlGeneratorFactory
{
    /// <inheritdoc />
    public QuerySqlGenerator Create() => new TursoDatabaseQuerySqlGenerator(dependencies, options.ExactDecimals);
}
