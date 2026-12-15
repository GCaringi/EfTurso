using EfTurso.FunctionalTests.TestUtilities;
using Microsoft.EntityFrameworkCore.TestUtilities;

namespace Microsoft.EntityFrameworkCore.Query;

#nullable disable

/// <summary>
/// Fase 5 conformance: Northwind Select/projection queries against Turso Cloud.
/// </summary>
[Collection("Cloud")]
[TursoCloudCondition]
public class TursoNorthwindSelectQueryTest : NorthwindSelectQueryRelationalTestBase<TursoNorthwindQueryFixture<NoopModelCustomizer>>
{
    public TursoNorthwindSelectQueryTest(
        TursoNorthwindQueryFixture<NoopModelCustomizer> fixture,
        ITestOutputHelper testOutputHelper)
        : base(fixture)
    {
        Fixture.TestSqlLoggerFactory.Clear();
        Fixture.TestSqlLoggerFactory.SetTestOutputHelper(testOutputHelper);
    }

    // The query pipeline reused from Microsoft.EntityFrameworkCore.Sqlite cannot translate the SQL
    // APPLY operation, so these upstream tests (which run on SQL Server) fail at translation time on
    // every Sqlite-derived provider, before any request reaches the server. As in the GroupBy suite,
    // each one is overridden to assert the exact "not supported" exception instead of silently
    // dropping it. The last three fail with other translation errors that native
    // Microsoft.EntityFrameworkCore.Sqlite 10.0.10 produces identically (verified with
    // UseSqlite("Data Source=:memory:") against the same NorthwindContext and queries).

    public override Task Collection_projection_selecting_outer_element_followed_by_take(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.Collection_projection_selecting_outer_element_followed_by_take(async));

    public override Task Correlated_collection_after_distinct_not_containing_original_identifier(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.Correlated_collection_after_distinct_not_containing_original_identifier(async));

    public override Task Correlated_collection_after_distinct_with_complex_projection_containing_original_identifier(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.Correlated_collection_after_distinct_with_complex_projection_containing_original_identifier(async));

    public override Task Correlated_collection_after_groupby_with_complex_projection_containing_original_identifier(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.Correlated_collection_after_groupby_with_complex_projection_containing_original_identifier(async));

    public override Task Correlated_collection_after_groupby_with_complex_projection_not_containing_original_identifier(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.Correlated_collection_after_groupby_with_complex_projection_not_containing_original_identifier(async));

    public override Task Projecting_after_navigation_and_distinct(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.Projecting_after_navigation_and_distinct(async));

    public override Task Reverse_in_SelectMany_with_Take(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.Reverse_in_SelectMany_with_Take(async));

    public override Task Reverse_in_projection_subquery(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.Reverse_in_projection_subquery(async));

    public override Task Reverse_in_projection_subquery_single_result(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.Reverse_in_projection_subquery_single_result(async));

    public override Task SelectMany_correlated_with_outer_1(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.SelectMany_correlated_with_outer_1(async));

    public override Task SelectMany_correlated_with_outer_2(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.SelectMany_correlated_with_outer_2(async));

    public override Task SelectMany_correlated_with_outer_3(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.SelectMany_correlated_with_outer_3(async));

    public override Task SelectMany_correlated_with_outer_4(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.SelectMany_correlated_with_outer_4(async));

    public override Task SelectMany_correlated_with_outer_5(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.SelectMany_correlated_with_outer_5(async));

    public override Task SelectMany_correlated_with_outer_6(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.SelectMany_correlated_with_outer_6(async));

    public override Task SelectMany_correlated_with_outer_7(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.SelectMany_correlated_with_outer_7(async));

    public override Task SelectMany_whose_selector_references_outer_source(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.SelectMany_whose_selector_references_outer_source(async));

    public override Task SelectMany_with_collection_being_correlated_subquery_which_references_inner_and_outer_entity(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.SelectMany_with_collection_being_correlated_subquery_which_references_inner_and_outer_entity(async));

    public override Task Select_nested_collection_deep(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.Select_nested_collection_deep(async));

    public override Task Select_nested_collection_deep_distinct_no_identifiers(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.Select_nested_collection_deep_distinct_no_identifiers(async));

    public override Task Set_operation_in_pending_collection(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.Set_operation_in_pending_collection(async));

    public override Task Take_on_correlated_collection_in_first(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.Take_on_correlated_collection_in_first(async));

    public override Task SelectMany_over_inline_array_projecting_range_variable_and_outer(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.SelectMany_over_inline_array_projecting_range_variable_and_outer(async));

    public override Task Take_on_top_level_and_on_collection_projection_with_outer_apply(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.Take_on_top_level_and_on_collection_projection_with_outer_apply(async));

    public override Task Correlated_collection_after_distinct_with_complex_projection_not_containing_original_identifier(bool async)
        => UnsupportedQueryAssert.InsufficientInformationToIdentifyCollectionJoin(() => base.Correlated_collection_after_distinct_with_complex_projection_not_containing_original_identifier(async));

    public override Task Member_binding_after_ctor_arguments_fails_with_client_eval(bool async)
        => UnsupportedQueryAssert.ExpressionCouldNotBeTranslated(() => base.Member_binding_after_ctor_arguments_fails_with_client_eval(async));

    public override Task SelectMany_with_collection_being_correlated_subquery_which_references_non_mapped_properties_from_inner_and_outer_entity(bool async)
        => UnsupportedQueryAssert.EfPropertyOnDefaultEntity(() => base.SelectMany_with_collection_being_correlated_subquery_which_references_non_mapped_properties_from_inner_and_outer_entity(async));
}
