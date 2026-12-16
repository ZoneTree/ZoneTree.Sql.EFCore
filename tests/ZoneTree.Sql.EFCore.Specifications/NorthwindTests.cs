using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.BulkUpdates;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.TestModels.Northwind;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Xunit;
using static ZoneTree.Sql.EFCore.Specifications.NorthwindAssertions;
#if NET10_0
using Xunit.Abstractions;
#endif

namespace ZoneTree.Sql.EFCore.Specifications;

// EF translates these correlated selections to APPLY, which ZoneTree does
// not implement. Assert the exact unsupported operation for each query shape.
internal static class NorthwindAssertions
{
    internal static async Task RequiresApply(Func<Task> query, string kind)
        => Assert.Equal($"ZoneTree.Sql does not support {kind} APPLY.",
            (await Assert.ThrowsAsync<NotSupportedException>(query)).Message);
}

public sealed class ZoneTreeNorthwindContext(DbContextOptions options) : NorthwindRelationalContext(options);

// Each suite owns a separate in-memory database. A shared store name would
// cause EF's test store index to skip seeding the second connection.
public sealed class NorthwindStore<TSuite> : NorthwindQueryRelationalFixture<NoopModelCustomizer>
{
    protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    protected override Type ContextType => typeof(ZoneTreeNorthwindContext);
    protected override string StoreName => typeof(TSuite).Name;
}

public sealed class NorthwindJoins(NorthwindStore<NorthwindJoins> store)
    : NorthwindJoinQueryRelationalTestBase<NorthwindStore<NorthwindJoins>>(store)
{
#if NET11_0_OR_GREATER
    // Unlike the default relational expectation, local byte arrays can
    // participate in joins. Reuse the same query after replacing its input.
    public override async Task Join_local_bytes_closure_is_cached_correctly(bool async)
    {
        byte[] ids = [1, 2];
        Task Check() => AssertQueryScalar(async,
            ss => from e in ss.Set<Employee>() join id in ids on e.EmployeeID equals id select e.EmployeeID);
        await Check();
        ids = [3];
        await Check();
    }
#endif

    public override Task SelectMany_with_client_eval(bool async)
        => RequiresApply(() => base.SelectMany_with_client_eval(async), "CROSS");

    public override Task SelectMany_with_client_eval_with_collection_shaper(bool async)
        => RequiresApply(() => base.SelectMany_with_client_eval_with_collection_shaper(async), "CROSS");

    public override Task SelectMany_with_client_eval_with_collection_shaper_ignored(bool async)
        => RequiresApply(() => base.SelectMany_with_client_eval_with_collection_shaper_ignored(async), "CROSS");

    public override Task SelectMany_with_selecting_outer_element(bool async)
        => RequiresApply(() => base.SelectMany_with_selecting_outer_element(async), "CROSS");

    public override Task SelectMany_with_selecting_outer_entity(bool async)
        => RequiresApply(() => base.SelectMany_with_selecting_outer_entity(async), "CROSS");

    public override Task SelectMany_with_selecting_outer_entity_column_and_inner_column(bool async)
        => RequiresApply(() => base.SelectMany_with_selecting_outer_entity_column_and_inner_column(async), "CROSS");

    public override Task Take_in_collection_projection_with_FirstOrDefault_on_top_level(bool async)
        => RequiresApply(() => base.Take_in_collection_projection_with_FirstOrDefault_on_top_level(async), "OUTER");
}

public sealed class NorthwindGroups(NorthwindStore<NorthwindGroups> store)
    : NorthwindGroupByQueryRelationalTestBase<NorthwindStore<NorthwindGroups>>(store)
{
#if NET11_0_OR_GREATER
    // Several orders can have the same date. Break ties before filtering.
    public override Task GroupBy_ResultSelector_Entire_Entity_Where(bool async)
        => AssertQuery(async, ss => ss.Set<Order>()
            .GroupBy(o => o.CustomerID, (key, orders) =>
                orders.OrderByDescending(o => o.OrderDate).ThenBy(o => o.OrderID).First())
            .Where(o => o.EmployeeID == 6u));
#endif

    public override Task AsEnumerable_in_subquery_for_GroupBy(bool async)
        => RequiresApply(() => base.AsEnumerable_in_subquery_for_GroupBy(async), "OUTER");

    public override Task Complex_query_with_groupBy_in_subquery1(bool async)
        => RequiresApply(() => base.Complex_query_with_groupBy_in_subquery1(async), "OUTER");

    public override Task Complex_query_with_groupBy_in_subquery2(bool async)
        => RequiresApply(() => base.Complex_query_with_groupBy_in_subquery2(async), "OUTER");

    public override Task Complex_query_with_groupBy_in_subquery3(bool async)
        => RequiresApply(() => base.Complex_query_with_groupBy_in_subquery3(async), "OUTER");

    public override Task Complex_query_with_groupBy_in_subquery4(bool async)
        => RequiresApply(() => base.Complex_query_with_groupBy_in_subquery4(async), "OUTER");

    public override Task Complex_query_with_group_by_in_subquery5(bool async)
        => RequiresApply(() => base.Complex_query_with_group_by_in_subquery5(async), "OUTER");

    public override Task Select_correlated_collection_after_GroupBy_aggregate_when_identifier_changes_to_complex(bool async)
        => RequiresApply(() => base.Select_correlated_collection_after_GroupBy_aggregate_when_identifier_changes_to_complex(async), "OUTER");

    public override Task Select_nested_collection_with_groupby(bool async)
        => RequiresApply(() => base.Select_nested_collection_with_groupby(async), "OUTER");

    public override Task Select_uncorrelated_collection_with_groupby_multiple_collections_work(bool async)
        => RequiresApply(() => base.Select_uncorrelated_collection_with_groupby_multiple_collections_work(async), "OUTER");

    public override Task Select_uncorrelated_collection_with_groupby_when_outer_is_distinct(bool async)
        => RequiresApply(() => base.Select_uncorrelated_collection_with_groupby_when_outer_is_distinct(async), "OUTER");

    public override Task Select_uncorrelated_collection_with_groupby_works(bool async)
        => RequiresApply(() => base.Select_uncorrelated_collection_with_groupby_works(async), "OUTER");
}

public sealed class NorthwindAggregates(NorthwindStore<NorthwindAggregates> store)
    : NorthwindAggregateOperatorsQueryRelationalTestBase<NorthwindStore<NorthwindAggregates>>(store)
{
#if NET10_0
    // Match EF 11's five-place comparison for REAL-to-decimal aggregates.
    public override Task Type_casting_inside_sum(bool async)
        => AssertSum(async, ss => ss.Set<OrderDetail>(), d => (decimal)d.Discount,
            asserter: (expected, actual) => Assert.Equal(expected, actual, 5));
#endif

    public override Task Contains_with_local_anonymous_type_array_closure(bool async)
        => AssertTranslationFailed(() => base.Contains_with_local_anonymous_type_array_closure(async));

    public override Task Contains_with_local_tuple_array_closure(bool async)
        => AssertTranslationFailed(() => base.Contains_with_local_tuple_array_closure(async));

    public override Task Multiple_collection_navigation_with_FirstOrDefault_chained(bool async)
        => RequiresApply(() => base.Multiple_collection_navigation_with_FirstOrDefault_chained(async), "OUTER");
}

public sealed class NorthwindSets(NorthwindStore<NorthwindSets> store)
    : NorthwindSetOperationsQueryRelationalTestBase<NorthwindStore<NorthwindSets>>(store)
{
    public override async Task Client_eval_Union_FirstOrDefault(bool async)
        => Assert.Equal(RelationalStrings.SetOperationsNotAllowedAfterClientEvaluation,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => base.Client_eval_Union_FirstOrDefault(async))).Message);
}

public sealed class NorthwindPredicates(NorthwindStore<NorthwindPredicates> store)
    : NorthwindWhereQueryRelationalTestBase<NorthwindStore<NorthwindPredicates>>(store)
{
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

public sealed class NorthwindProjections(NorthwindStore<NorthwindProjections> store)
    : NorthwindSelectQueryRelationalTestBase<NorthwindStore<NorthwindProjections>>(store)
{
    public override Task Collection_projection_selecting_outer_element_followed_by_take(bool async)
        => RequiresApply(() => base.Collection_projection_selecting_outer_element_followed_by_take(async), "OUTER");

    public override Task Correlated_collection_after_distinct_not_containing_original_identifier(bool async)
        => RequiresApply(() => base.Correlated_collection_after_distinct_not_containing_original_identifier(async), "OUTER");

    public override Task Correlated_collection_after_distinct_with_complex_projection_containing_original_identifier(bool async)
        => RequiresApply(() => base.Correlated_collection_after_distinct_with_complex_projection_containing_original_identifier(async), "OUTER");

    public override async Task Correlated_collection_after_distinct_with_complex_projection_not_containing_original_identifier(bool async)
        => Assert.Equal(RelationalStrings.InsufficientInformationToIdentifyElementOfCollectionJoin,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => base.Correlated_collection_after_distinct_with_complex_projection_not_containing_original_identifier(async))).Message);

    public override Task Correlated_collection_after_groupby_with_complex_projection_containing_original_identifier(bool async)
        => RequiresApply(() => base.Correlated_collection_after_groupby_with_complex_projection_containing_original_identifier(async), "OUTER");

    public override Task Correlated_collection_after_groupby_with_complex_projection_not_containing_original_identifier(bool async)
        => RequiresApply(() => base.Correlated_collection_after_groupby_with_complex_projection_not_containing_original_identifier(async), "OUTER");

    public override Task Member_binding_after_ctor_arguments_fails_with_client_eval(bool async)
        => AssertTranslationFailed(() => base.Member_binding_after_ctor_arguments_fails_with_client_eval(async));

    public override Task Projecting_after_navigation_and_distinct(bool async)
        => RequiresApply(() => base.Projecting_after_navigation_and_distinct(async), "OUTER");

    public override Task Reverse_in_SelectMany_with_Take(bool async)
        => RequiresApply(() => base.Reverse_in_SelectMany_with_Take(async), "CROSS");

    public override Task Reverse_in_projection_subquery(bool async)
        => RequiresApply(() => base.Reverse_in_projection_subquery(async), "OUTER");

    public override Task Reverse_in_projection_subquery_single_result(bool async)
        => RequiresApply(() => base.Reverse_in_projection_subquery_single_result(async), "OUTER");

    public override Task SelectMany_correlated_with_outer_1(bool async)
        => RequiresApply(() => base.SelectMany_correlated_with_outer_1(async), "CROSS");

    public override Task SelectMany_correlated_with_outer_2(bool async)
        => RequiresApply(() => base.SelectMany_correlated_with_outer_2(async), "CROSS");

    public override Task SelectMany_correlated_with_outer_3(bool async)
        => RequiresApply(() => base.SelectMany_correlated_with_outer_3(async), "OUTER");

    public override Task SelectMany_correlated_with_outer_4(bool async)
        => RequiresApply(() => base.SelectMany_correlated_with_outer_4(async), "OUTER");

    public override Task SelectMany_correlated_with_outer_5(bool async)
        => RequiresApply(() => base.SelectMany_correlated_with_outer_5(async), "OUTER");

    public override Task SelectMany_correlated_with_outer_6(bool async)
        => RequiresApply(() => base.SelectMany_correlated_with_outer_6(async), "OUTER");

    public override Task SelectMany_correlated_with_outer_7(bool async)
        => RequiresApply(() => base.SelectMany_correlated_with_outer_7(async), "OUTER");

#if NET11_0_OR_GREATER
    public override Task SelectMany_over_inline_array_projecting_range_variable_and_outer(bool async)
        => RequiresApply(() => base.SelectMany_over_inline_array_projecting_range_variable_and_outer(async), "CROSS");
#endif

    public override Task SelectMany_whose_selector_references_outer_source(bool async)
        => RequiresApply(() => base.SelectMany_whose_selector_references_outer_source(async), "CROSS");

    public override Task SelectMany_with_collection_being_correlated_subquery_which_references_inner_and_outer_entity(bool async)
        => RequiresApply(() => base.SelectMany_with_collection_being_correlated_subquery_which_references_inner_and_outer_entity(async), "CROSS");

    public override Task SelectMany_with_collection_being_correlated_subquery_which_references_non_mapped_properties_from_inner_and_outer_entity(bool async)
        => AssertUnableToTranslateEFProperty(() => base.SelectMany_with_collection_being_correlated_subquery_which_references_non_mapped_properties_from_inner_and_outer_entity(async));

    public override Task Select_nested_collection_deep(bool async)
        => RequiresApply(() => base.Select_nested_collection_deep(async), "OUTER");

    public override Task Select_nested_collection_deep_distinct_no_identifiers(bool async)
        => RequiresApply(() => base.Select_nested_collection_deep_distinct_no_identifiers(async), "OUTER");

    public override Task Set_operation_in_pending_collection(bool async)
        => RequiresApply(() => base.Set_operation_in_pending_collection(async), "OUTER");

    public override Task Take_on_correlated_collection_in_first(bool async)
        => RequiresApply(() => base.Take_on_correlated_collection_in_first(async), "OUTER");

    public override Task Take_on_top_level_and_on_collection_projection_with_outer_apply(bool async)
        => RequiresApply(() => base.Take_on_top_level_and_on_collection_projection_with_outer_apply(async), "OUTER");
}

public sealed class NorthwindCompiled(NorthwindStore<NorthwindCompiled> store)
    : NorthwindCompiledQueryTestBase<NorthwindStore<NorthwindCompiled>>(store);

public sealed class NorthwindWrites(NorthwindWrites.Store store, ITestOutputHelper output)
    : NorthwindBulkUpdatesRelationalTestBase<NorthwindWrites.Store>(store, output)
{
    // The upstream row count assumes sorted groups and orders. SQL does
    // not guarantee either order for First() without OrderBy().
    public override Task Delete_Where_predicate_with_GroupBy_aggregate(bool async)
        => AssertDelete(async, ss => ss.Set<OrderDetail>()
            .Where(d => d.OrderID < ss.Set<Order>().GroupBy(o => o.CustomerID)
                .Where(g => g.Count() > 11).OrderBy(g => g.Key)
                .Select(g => g.OrderBy(o => o.OrderID).First()).First().OrderID),
            rowsAffectedCount: 284);

    public override Task Delete_with_cross_apply(bool async)
        => RequiresApply(() => base.Delete_with_cross_apply(async), "CROSS");

    public override Task Delete_with_outer_apply(bool async)
        => RequiresApply(() => base.Delete_with_outer_apply(async), "OUTER");

    public override Task Update_with_cross_apply_set_constant(bool async)
        => RequiresApply(() => base.Update_with_cross_apply_set_constant(async), "CROSS");

    public override Task Update_with_cross_join_cross_apply_set_constant(bool async)
        => RequiresApply(() => base.Update_with_cross_join_cross_apply_set_constant(async), "CROSS");

    public override Task Update_with_cross_join_outer_apply_set_constant(bool async)
        => RequiresApply(() => base.Update_with_cross_join_outer_apply_set_constant(async), "OUTER");

    public override Task Update_with_outer_apply_set_constant(bool async)
        => RequiresApply(() => base.Update_with_outer_apply_set_constant(async), "OUTER");

    public sealed class Store : NorthwindBulkUpdatesRelationalFixture<NoopModelCustomizer>
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
        protected override Type ContextType => typeof(ZoneTreeNorthwindContext);
    }
}
