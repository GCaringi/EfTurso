using EfTurso.FunctionalTests.TestUtilities;
using Microsoft.EntityFrameworkCore.TestUtilities;

namespace Microsoft.EntityFrameworkCore.Query;

#nullable disable

/// <summary>
/// Northwind aggregates, <c>MaxBy</c> and <c>MinBy</c> of EF Core 11 included (#165).
/// The overrides are the ones of the Sqlite provider (<c>NorthwindAggregateOperatorsQuerySqliteTest</c>), whose pipeline this provider reuses.
/// </summary>
[Collection("Cloud")]
[TursoCloudCondition]
public class TursoNorthwindAggregateOperatorsQueryTest : NorthwindAggregateOperatorsQueryRelationalTestBase<TursoNorthwindQueryFixture<NoopModelCustomizer>>
{
    public TursoNorthwindAggregateOperatorsQueryTest(
        TursoNorthwindQueryFixture<NoopModelCustomizer> fixture,
        ITestOutputHelper testOutputHelper)
        : base(fixture)
    {
        Fixture.TestSqlLoggerFactory.Clear();
        Fixture.TestSqlLoggerFactory.SetTestOutputHelper(testOutputHelper);
    }

    public override Task Multiple_collection_navigation_with_FirstOrDefault_chained(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.Multiple_collection_navigation_with_FirstOrDefault_chained(async));

    public override Task Contains_with_local_anonymous_type_array_closure(bool async)
        => AssertTranslationFailed(() => base.Contains_with_local_anonymous_type_array_closure(async));

    public override Task Contains_with_local_tuple_array_closure(bool async)
        => AssertTranslationFailed(() => base.Contains_with_local_tuple_array_closure(async));
}
