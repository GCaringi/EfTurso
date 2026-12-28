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

namespace EfTurso.Query.Internal;

/// <summary>
/// The method translations of the Sqlite provider, without <c>Regex.IsMatch</c>.
/// </summary>
/// <remarks>
/// The Sqlite provider writes it with the <c>REGEXP</c> operator, which calls a function that SQLite leaves to the
/// application: <c>Microsoft.Data.Sqlite</c> registers one on its local connection, but the server has none (#247).
/// Without a translation EF Core runs it on the client in the last <c>Select</c>, and anywhere else refuses the query
/// with an error that names the method.
/// </remarks>
public class TursoMethodCallTranslatorProvider : SqliteMethodCallTranslatorProvider
{
    /// <summary>
    /// This is an internal API that supports the EfTurso infrastructure and not
    /// subject to the same compatibility standards as public APIs.
    /// </summary>
    public TursoMethodCallTranslatorProvider(RelationalMethodCallTranslatorProviderDependencies dependencies)
        : base(dependencies)
    {
    }

    /// <inheritdoc />
    public override SqlExpression? Translate(
        IModel model,
        SqlExpression? instance,
        MethodInfo method,
        IReadOnlyList<SqlExpression> arguments,
        IDiagnosticsLogger<DbLoggerCategory.Query> logger)
    {
        // The result is checked, not the method: a function of the model or of a plugin may map it to something else.
        var translation = base.Translate(model, instance, method, arguments, logger);
        return translation is RegexpExpression ? null : translation;
    }
}
