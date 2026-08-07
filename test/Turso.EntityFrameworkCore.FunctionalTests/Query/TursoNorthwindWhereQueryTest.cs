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

    // Tuple/anonymous-type comparisons are not translated by the SQLite family of providers
    // (the Sqlite functional tests override these identically — issue #14672).
    public override Task Where_compare_constructed_equal(bool async)
        => AssertTranslationFailed(() => base.Where_compare_constructed_equal(async));

    public override Task Where_compare_constructed_multi_value_equal(bool async)
        => AssertTranslationFailed(() => base.Where_compare_constructed_multi_value_equal(async));

    public override Task Where_compare_constructed_multi_value_not_equal(bool async)
        => AssertTranslationFailed(() => base.Where_compare_constructed_multi_value_not_equal(async));

    public override Task Where_compare_tuple_constructed_equal(bool async)
        => AssertTranslationFailed(() => base.Where_compare_tuple_constructed_equal(async));

    public override Task Where_compare_tuple_constructed_multi_value_equal(bool async)
        => AssertTranslationFailed(() => base.Where_compare_tuple_constructed_multi_value_equal(async));

    public override Task Where_compare_tuple_constructed_multi_value_not_equal(bool async)
        => AssertTranslationFailed(() => base.Where_compare_tuple_constructed_multi_value_not_equal(async));

    public override Task Where_compare_tuple_create_constructed_equal(bool async)
        => AssertTranslationFailed(() => base.Where_compare_tuple_create_constructed_equal(async));

    public override Task Where_compare_tuple_create_constructed_multi_value_equal(bool async)
        => AssertTranslationFailed(() => base.Where_compare_tuple_create_constructed_multi_value_equal(async));

    public override Task Where_compare_tuple_create_constructed_multi_value_not_equal(bool async)
        => AssertTranslationFailed(() => base.Where_compare_tuple_create_constructed_multi_value_not_equal(async));
}
