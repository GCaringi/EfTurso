namespace Turso.EntityFrameworkCore.FunctionalTests;

/// <summary>
/// Placeholder functional tests for the Turso EF Core provider.
///
/// Phase 5 of the roadmap will replace these with the official
/// EF Core Specification Tests (Microsoft.EntityFrameworkCore.Specification.Tests).
/// </summary>
public class ProviderSmokeTests
{
    [Fact]
    public void Provider_References_Resolve()
    {
        // Verify that the Turso EF Core types are accessible
        var extensionType = typeof(Infrastructure.TursoOptionsExtension);
        Assert.NotNull(extensionType);

        var connectionType = typeof(Infrastructure.TursoRelationalConnection);
        Assert.NotNull(connectionType);
    }
}
