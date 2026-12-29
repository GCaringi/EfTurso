namespace EfTurso.TestInfrastructure;

/// <summary>
/// Decides which Turso server the integration and conformance tests talk to.
///
/// <list type="bullet">
/// <item><c>TURSO_TEST_TARGET=local</c> (the default): a local <c>sqld</c> container started with
/// <c>docker compose up -d</c> (see <c>docker-compose.yml</c>), reached at <c>TURSO_LOCAL_URL</c>
/// (default <c>http://localhost:8080</c>) with no auth token.</item>
/// <item><c>TURSO_TEST_TARGET=sqlite</c>: a temporary SQLite file, without a server. Only for EfTurso.FunctionalTests.</item>
/// <item>In the test projects of EfTurso.Database (the constant <c>TURSO_DATABASE</c>) the default is a temporary Turso Database
/// file, which needs no server either.</item>
/// <item><c>TURSO_TEST_TARGET=cloud</c>: a real Turso Cloud database, from <c>TURSO_URL</c> and
/// <c>TURSO_TOKEN</c>. Run before publishing an alpha, beta or release build.</item>
/// </list>
///
/// This file is compiled into every test project that needs it (linked source, not a project
/// reference), so there is a single place that resolves the target.
/// </summary>
internal static class TursoTestTarget
{
    public const string TargetVariable = "TURSO_TEST_TARGET";
    public const string LocalUrlVariable = "TURSO_LOCAL_URL";
    public const string DefaultLocalUrl = "http://localhost:8080";

    private static readonly Lazy<bool> LocalReachable = new(ProbeLocalServer);

    /// <summary>True when the tests are pointed at Turso Cloud instead of the local container.</summary>
    public static bool IsCloud
        => string.Equals(Environment.GetEnvironmentVariable(TargetVariable), "cloud", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the tests run on a file, without a server. The project decides the engine.</summary>
    public static bool IsLocalFile
#if TURSO_DATABASE
        => !IsCloud;
#else
        => string.Equals(Environment.GetEnvironmentVariable(TargetVariable), "sqlite", StringComparison.OrdinalIgnoreCase);
#endif

    /// <summary>True when the tests run on a SQLite file.</summary>
    public static bool IsSqlite => IsLocalFile && !IsTursoDatabase;

    /// <summary>True when the tests are those of EfTurso.Database.</summary>
#if TURSO_DATABASE
    public static bool IsTursoDatabase => true;
#else
    public static bool IsTursoDatabase => false;
#endif

    private static readonly Lazy<string> LocalFile = new(() =>
    {
        var path = Path.Combine(Path.GetTempPath(), $"efturso-tests-{Guid.NewGuid():N}.db");
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            foreach (var suffix in new[] { "", "-wal", "-shm", "-log" })
            {
                try
                {
                    File.Delete(path + suffix);
                }
                catch (IOException)
                {
                    // A test left a connection open: the file stays in the temporary folder.
                }
            }
        };
        File.WriteAllBytes(path, []); // the tests run in any order, and some ask whether the database exists
        return path;
    });

    /// <summary>The local <c>sqld</c> base URL.</summary>
    public static string LocalUrl
        => Environment.GetEnvironmentVariable(LocalUrlVariable) is { Length: > 0 } url ? url.TrimEnd('/') : DefaultLocalUrl;

    /// <summary>True when the selected target can be used (credentials set / local server answering).</summary>
    public static bool IsAvailable
        => IsLocalFile || (IsCloud ? CloudCredentialsConfigured : LocalReachable.Value);

    /// <summary>The connection string for the selected target.</summary>
    public static string ConnectionString
        => IsLocalFile
            ? $"Data Source={LocalFile.Value}"
            : IsCloud
            ? $"Server={Environment.GetEnvironmentVariable("TURSO_URL")};Token={Environment.GetEnvironmentVariable("TURSO_TOKEN")}"
            : $"Server={LocalUrl}";

    /// <summary>Why the tests are skipped when <see cref="IsAvailable"/> is false.</summary>
    public static string SkipReason
        => IsCloud
            ? "TURSO_TEST_TARGET=cloud requires TURSO_URL and TURSO_TOKEN."
            : $"No sqld server answering at {LocalUrl}. Start it with 'docker compose up -d' "
              + $"(or set {TargetVariable}=cloud with TURSO_URL/TURSO_TOKEN to use Turso Cloud).";

    private static bool CloudCredentialsConfigured
        => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TURSO_URL"))
           && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TURSO_TOKEN"));

    private static bool ProbeLocalServer()
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            using var request = new HttpRequestMessage(HttpMethod.Get, LocalUrl + "/health");
            using var response = http.Send(request);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            return false;
        }
    }
}

/// <summary>
/// Runs a [Fact] against the selected Turso target (local <c>sqld</c> by default), and skips it,
/// with the reason, when that target is not available.
/// </summary>
internal sealed class TursoFactAttribute : FactAttribute
{
    public TursoFactAttribute()
    {
        if (!TursoTestTarget.IsAvailable)
        {
            Skip = TursoTestTarget.SkipReason;
        }
    }
}

/// <summary>
/// Same as <see cref="TursoFactAttribute"/> for a [Theory].
/// </summary>
internal sealed class TursoTheoryAttribute : TheoryAttribute
{
    public TursoTheoryAttribute()
    {
        if (!TursoTestTarget.IsAvailable)
        {
            Skip = TursoTestTarget.SkipReason;
        }
    }
}

/// <summary>
/// Same as <see cref="TursoTheoryAttribute"/> for behavior that only Turso Cloud has: skipped on a local <c>sqld</c>.
/// </summary>
internal sealed class TursoCloudTheoryAttribute : TheoryAttribute
{
    public TursoCloudTheoryAttribute()
    {
        if (!TursoTestTarget.IsCloud)
        {
            Skip = "Turso Cloud only (TURSO_TEST_TARGET=cloud): a local sqld answers differently.";
        }
        else if (!TursoTestTarget.IsAvailable)
        {
            Skip = TursoTestTarget.SkipReason;
        }
    }
}
