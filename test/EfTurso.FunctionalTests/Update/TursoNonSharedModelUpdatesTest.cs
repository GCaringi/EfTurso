using EfTurso.FunctionalTests.TestUtilities;
using Microsoft.EntityFrameworkCore.TestUtilities;

namespace Microsoft.EntityFrameworkCore.Update;

#nullable disable

/// <summary>
/// Fase 5 conformance: SaveChanges update pipeline on runtime-built (non-shared) models against
/// Turso Cloud, inheriting the official <c>NonSharedModelUpdatesTestBase</c>. Mirrors
/// <c>NonSharedModelUpdatesSqliteTest</c> (SQL-baseline assertions omitted); the store factory is
/// the only Turso-specific piece.
/// </summary>
[Collection("Cloud")]
[Trait("Category", "CloudSmoke")]
[TursoCloudCondition]
public class TursoNonSharedModelUpdatesTest(NonSharedFixture fixture)
    : NonSharedModelUpdatesTestBase(fixture)
{
    protected override ITestStoreFactory NonSharedTestStoreFactory
        => TursoTestStoreFactory.Instance;
}
