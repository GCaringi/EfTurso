using Microsoft.EntityFrameworkCore.TestUtilities;
using Turso.EntityFrameworkCore.FunctionalTests.TestUtilities;
using Xunit.Abstractions;
using Xunit;

namespace Microsoft.EntityFrameworkCore.Query;

#nullable disable

/// <summary>
/// Fase 5 conformance: Northwind Where queries against Turso Cloud, inheriting the official
/// <c>NorthwindWhereQueryRelationalTestBase</c>. Gated by <c>[Collection("Cloud")]</c> and skipped
/// (not failed) when TURSO_URL/TURSO_TOKEN are unset.
/// </summary>
[Collection("Cloud")]
[TursoCloudCondition]
public class TursoNorthwindWhereQueryTest : NorthwindWhereQueryRelationalTestBase<TursoNorthwindQueryFixture<NoopModelCustomizer>>
{
    public TursoNorthwindWhereQueryTest(
        TursoNorthwindQueryFixture<NoopModelCustomizer> fixture,
        ITestOutputHelper testOutputHelper)
        : base(fixture)
    {
        Fixture.TestSqlLoggerFactory.Clear();
        Fixture.TestSqlLoggerFactory.SetTestOutputHelper(testOutputHelper);
    }
}
