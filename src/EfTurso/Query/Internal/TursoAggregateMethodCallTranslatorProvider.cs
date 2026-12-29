// EF1001 is suppressed in this file on purpose: it derives from an internal type of the Sqlite provider
// (see TursoQueryTranslationPostprocessor for the rationale, #22).
#pragma warning disable EF1001

using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Sqlite.Query.Internal;

#if TURSO_DATABASE
namespace EfTurso.Database.Query.Internal;
#else
namespace EfTurso.Query.Internal;
#endif

/// <summary>
/// The aggregate translations of the Sqlite provider, without the ordered <c>string.Join</c> and <c>string.Concat</c>.
/// </summary>
/// <remarks>
/// EF Core 11 writes them as <c>group_concat(x, ', ' ORDER BY y)</c> when the SQLite library on this machine is 3.44 or
/// later. That says nothing about the server: sqld is built on SQLite 3.45, but its SQL parser refuses an <c>ORDER BY</c>
/// inside an aggregate (#165). Without a translation EF Core reads the ordered values and joins them on the client, as
/// EF Core 10 does.
/// </remarks>
public class TursoAggregateMethodCallTranslatorProvider : SqliteAggregateMethodCallTranslatorProvider
{
    /// <summary>
    /// This is an internal API that supports the EfTurso infrastructure and not
    /// subject to the same compatibility standards as public APIs.
    /// </summary>
    public TursoAggregateMethodCallTranslatorProvider(RelationalAggregateMethodCallTranslatorProviderDependencies dependencies)
        : base(dependencies)
    {
    }

    /// <inheritdoc />
    public override SqlExpression? Translate(
        IModel model,
        MethodInfo method,
        EnumerableExpression source,
        IReadOnlyList<SqlExpression> arguments,
        IDiagnosticsLogger<DbLoggerCategory.Query> logger)
        => method.DeclaringType == typeof(string) && source.Orderings.Count > 0
            ? null
            : base.Translate(model, method, source, arguments, logger);
}
