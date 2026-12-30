using System.Diagnostics;
using System.Globalization;
using System.Reflection;

namespace EfTurso.Client;

/// <summary>
/// The spans of the provider (#130): one for each request to the server, from the source <c>EfTurso</c>. The HTTP span
/// that .NET emits is its child, so nothing that is already there (address, status, method) is repeated.
/// </summary>
/// <remarks>
/// The SQL text, the values of the parameters, the token and the messages of the errors are never recorded: a message
/// can contain a piece of the SQL or data. Without a listener no span is created, and the methods accept null.
/// </remarks>
internal static class TursoTracing
{
    public const string SourceName = "EfTurso";

    private static readonly ActivitySource Source = new(SourceName, GetVersion());

    /// <summary>
    /// Starts the span of a request. It becomes <see cref="Activity.Current"/>, so that the HTTP span goes under it.
    /// </summary>
    public static Activity? Start(HranaRequest request)
        => Start(
            request.Kind switch
            {
                HranaRequestKind.Execute or HranaRequestKind.BeginImmediate => "execute",
                HranaRequestKind.Chain or HranaRequestKind.Atomic => "batch",
                HranaRequestKind.Sequence => "sequence",
                HranaRequestKind.Describe => "describe",
                HranaRequestKind.Cursor => "cursor",
                _ => throw new ArgumentOutOfRangeException(nameof(request)),
            },
            request.Statements.Count);

    /// <summary>Starts the span of a request that only closes a stream. Its failures are ignored, here as elsewhere.</summary>
    public static Activity? StartClose() => Start("close", 0);

    private static Activity? Start(string kind, int statements)
    {
        if (!Source.HasListeners())
        {
            return null;
        }

        // Given at the start, because a sampler sees only these.
        var tags = new ActivityTagsCollection
        {
            ["db.system.name"] = "turso",
            ["turso.request.kind"] = kind,
        };
        if (statements > 1)
        {
            tags["db.operation.batch.size"] = statements; // the conventions of OpenTelemetry leave it out for one statement
        }

        return Source.StartActivity("turso " + kind, ActivityKind.Client, default(ActivityContext), tags);
    }

    /// <summary>Marks the span as failed, with the code of the error and without its message.</summary>
    public static void Fail(Activity? activity, Exception exception)
    {
        if (activity is null)
        {
            return;
        }

        var error = exception as HranaException;
        if (error?.HranaCode is { } code)
        {
            activity.SetTag("db.response.status_code", code);
        }

        activity.SetTag(
            "error.type",
            error?.HranaCode ?? error?.StatusCode?.ToString(CultureInfo.InvariantCulture) ?? exception.GetType().FullName);
        activity.SetStatus(ActivityStatusCode.Error);
    }

    /// <summary>
    /// Ends a span that is not the current one. <see cref="Activity.Stop"/> alone would also change
    /// <see cref="Activity.Current"/>, which by now belongs to the application.
    /// </summary>
    public static void StopDetached(Activity? activity)
    {
        if (activity is null)
        {
            return;
        }

        var current = Activity.Current;
        activity.Stop();
        Activity.Current = current;
    }

    private static string? GetVersion()
        => typeof(TursoTracing).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0];
}
