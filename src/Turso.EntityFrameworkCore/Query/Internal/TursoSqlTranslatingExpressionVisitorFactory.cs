using Microsoft.EntityFrameworkCore.Query;

namespace Turso.EntityFrameworkCore.Query.Internal;

/// <summary>
/// Creates <see cref="TursoSqlTranslatingExpressionVisitor" /> instances.
/// </summary>
public class TursoSqlTranslatingExpressionVisitorFactory : IRelationalSqlTranslatingExpressionVisitorFactory
{
    /// <summary>
    /// This is an internal API that supports the Turso.EntityFrameworkCore infrastructure and not
    /// subject to the same compatibility standards as public APIs.
    /// </summary>
    public TursoSqlTranslatingExpressionVisitorFactory(
        RelationalSqlTranslatingExpressionVisitorDependencies dependencies)
        => Dependencies = dependencies;

    /// <summary>
    /// Relational provider-specific dependencies for this service.
    /// </summary>
    protected virtual RelationalSqlTranslatingExpressionVisitorDependencies Dependencies { get; }

    /// <inheritdoc />
    public virtual RelationalSqlTranslatingExpressionVisitor Create(
        QueryCompilationContext queryCompilationContext,
        QueryableMethodTranslatingExpressionVisitor queryableMethodTranslatingExpressionVisitor)
        => new TursoSqlTranslatingExpressionVisitor(
            Dependencies,
            queryCompilationContext,
            queryableMethodTranslatingExpressionVisitor);
}
