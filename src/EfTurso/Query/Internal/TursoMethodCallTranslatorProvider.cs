// EF1001 is suppressed in this file on purpose: it derives from an internal type of the Sqlite provider
// (see TursoQueryTranslationPostprocessor for the rationale, #22).
#pragma warning disable EF1001

using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Sqlite.Query.Internal;

#if TURSO_DATABASE
namespace EfTurso.Database.Query.Internal;
#else
namespace EfTurso.Query.Internal;
#endif

/// <summary>
/// This is an internal API that supports the EfTurso infrastructure and not
/// subject to the same compatibility standards as public APIs.
/// The methods of the Sqlite provider, and the distances between vectors (#281).
/// </summary>
public class TursoMethodCallTranslatorProvider : SqliteMethodCallTranslatorProvider
{
    /// <summary>
    /// This is an internal API that supports the EfTurso infrastructure and not
    /// subject to the same compatibility standards as public APIs.
    /// </summary>
    public TursoMethodCallTranslatorProvider(RelationalMethodCallTranslatorProviderDependencies dependencies)
        : base(dependencies)
        => AddTranslators([new VectorTranslator(dependencies.SqlExpressionFactory)]);

    private sealed class VectorTranslator(ISqlExpressionFactory factory) : IMethodCallTranslator
    {
        public SqlExpression? Translate(
            SqlExpression? instance, MethodInfo method, IReadOnlyList<SqlExpression> arguments, IDiagnosticsLogger<DbLoggerCategory.Query> logger)
        {
            if (method.DeclaringType != typeof(TursoDbFunctionsExtensions))
            {
                return null;
            }

            var name = method.Name switch
            {
                nameof(TursoDbFunctionsExtensions.VectorDistanceCosine) => "vector_distance_cos",
                nameof(TursoDbFunctionsExtensions.VectorDistanceL2) => "vector_distance_l2",
#if TURSO_DATABASE
                nameof(TursoDbFunctionsExtensions.VectorDistanceDot) => "vector_distance_dot",
#endif
                _ => throw new InvalidOperationException($"No translation for {method.Name}."),
            };

            // A value takes the type of the column, and with it the check on the number of dimensions.
            var mapping = arguments[1].TypeMapping ?? arguments[2].TypeMapping ?? TursoVectorTypeMapping.Default;
            var left = factory.ApplyTypeMapping(arguments[1], mapping);
            var right = factory.ApplyTypeMapping(arguments[2], mapping);

            // The engines fail on a NULL, and one row without a vector would stop the whole query. EF Core takes the
            // condition away where a value cannot be NULL. The function must not say that it passes a NULL on: EF Core 11
            // would then take the condition away everywhere.
            return factory.Case(
                [
                    new CaseWhenClause(
                        factory.AndAlso(factory.IsNotNull(left), factory.IsNotNull(right)),
                        factory.Function(name, [left, right], nullable: true, argumentsPropagateNullability: [false, false], typeof(double)))
                ],
                elseResult: null);
        }
    }
}
