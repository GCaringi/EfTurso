using Xunit;

namespace EfTurso.FunctionalTests;

/// <summary>
/// Runs a [Fact] only when Turso Cloud credentials are available in the environment
/// (same pattern as EfTurso.Data.Tests.CloudFactAttribute).
/// </summary>
public sealed class CloudFactAttribute : FactAttribute
{
    public CloudFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TURSO_URL"))
            || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TURSO_TOKEN")))
        {
            Skip = "Set TURSO_URL and TURSO_TOKEN to run Turso Cloud integration tests.";
        }
    }
}
