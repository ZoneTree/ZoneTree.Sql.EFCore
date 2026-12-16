using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.TestUtilities;
using static ZoneTree.Sql.EFCore.Specifications.QueryAssertions;

namespace ZoneTree.Sql.EFCore.Specifications;

public sealed class SplitNavigations(SplitNavigations.Store fixture)
    : ComplexNavigationsCollectionsSplitQueryRelationalTestBase<SplitNavigations.Store>(fixture)
{
    public override Task Complex_query_issue_21665(bool async)
        => RequiresApply(() => base.Complex_query_issue_21665(async), "CROSS");

    public override Task Complex_query_with_let_collection_projection_FirstOrDefault(bool async)
        => RequiresApply(() => base.Complex_query_with_let_collection_projection_FirstOrDefault(async), "CROSS");

    public override Task Complex_query_with_let_collection_projection_FirstOrDefault_with_ToList_on_inner_and_outer(bool async)
        => RequiresApply(() => base.Complex_query_with_let_collection_projection_FirstOrDefault_with_ToList_on_inner_and_outer(async), "OUTER");

    public override Task Filtered_include_Skip_Take_with_another_Skip_Take_on_top_level(bool async)
        => RequiresApply(() => base.Filtered_include_Skip_Take_with_another_Skip_Take_on_top_level(async), "CROSS");

    public override Task Filtered_include_Take_with_another_Take_on_top_level(bool async)
        => RequiresApply(() => base.Filtered_include_Take_with_another_Take_on_top_level(async), "CROSS");

    public override Task Filtered_include_and_non_filtered_include_followed_by_then_include_on_same_navigation(bool async)
        => RequiresApply(() => base.Filtered_include_and_non_filtered_include_followed_by_then_include_on_same_navigation(async), "CROSS");

    public override Task Filtered_include_multiple_multi_level_includes_with_first_level_using_filter_include_on_one_of_the_chains_only(bool async)
        => RequiresApply(() => base.Filtered_include_multiple_multi_level_includes_with_first_level_using_filter_include_on_one_of_the_chains_only(async), "CROSS");

    public override Task Filtered_include_outer_parameter_used_inside_filter(bool async)
        => RequiresApply(() => base.Filtered_include_outer_parameter_used_inside_filter(async), "CROSS");

    public override Task Filtered_include_same_filter_set_on_same_navigation_twice_followed_by_ThenIncludes(bool async)
        => RequiresApply(() => base.Filtered_include_same_filter_set_on_same_navigation_twice_followed_by_ThenIncludes(async), "CROSS");

    public override Task Filtered_include_with_Take_without_order_by_followed_by_ThenInclude_and_FirstOrDefault_on_top_level(bool async)
        => RequiresApply(() => base.Filtered_include_with_Take_without_order_by_followed_by_ThenInclude_and_FirstOrDefault_on_top_level(async), "CROSS");

    public override Task Filtered_include_with_Take_without_order_by_followed_by_ThenInclude_and_unordered_Take_on_top_level(bool async)
        => RequiresApply(() => base.Filtered_include_with_Take_without_order_by_followed_by_ThenInclude_and_unordered_Take_on_top_level(async), "CROSS");

    public override Task Include_inside_subquery(bool async)
        => RequiresApply(() => base.Include_inside_subquery(async), "CROSS");

    public override Task Projecting_collection_after_optional_reference_correlated_with_parent(bool async)
        => RequiresApply(() => base.Projecting_collection_after_optional_reference_correlated_with_parent(async), "CROSS");

    public override Task Projecting_collection_with_group_by_after_optional_reference_correlated_with_parent(bool async)
        => RequiresApply(() => base.Projecting_collection_with_group_by_after_optional_reference_correlated_with_parent(async), "CROSS");

    public override Task SelectMany_with_predicate_and_DefaultIfEmpty_projecting_root_collection_element_and_another_collection(bool async)
        => RequiresApply(() => base.SelectMany_with_predicate_and_DefaultIfEmpty_projecting_root_collection_element_and_another_collection(async), "OUTER");

    public override Task Skip_Take_Distinct_on_grouping_element(bool async)
        => RequiresApply(() => base.Skip_Take_Distinct_on_grouping_element(async), "CROSS");

    public override Task Skip_Take_Select_collection_Skip_Take(bool async)
        => RequiresApply(() => base.Skip_Take_Select_collection_Skip_Take(async), "CROSS");

    public override Task Skip_Take_on_grouping_element_inside_collection_projection(bool async)
        => RequiresApply(() => base.Skip_Take_on_grouping_element_inside_collection_projection(async), "CROSS");

    public override Task Skip_Take_on_grouping_element_with_reference_include(bool async)
        => RequiresApply(() => base.Skip_Take_on_grouping_element_with_reference_include(async), "CROSS");

    public override Task Take_Select_collection_Take(bool async)
        => RequiresApply(() => base.Take_Select_collection_Take(async), "CROSS");

    public sealed class Store : ComplexNavigationsQueryRelationalFixtureBase
    {
        protected override string StoreName => nameof(SplitNavigations);
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    }
}

public sealed class CompositeStore<TSuite> : CompositeKeysQueryRelationalFixtureBase
{
    protected override string StoreName => typeof(TSuite).Name;
    protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
}

public sealed class CompositeKeys(CompositeStore<CompositeKeys> fixture)
    : CompositeKeysQueryRelationalTestBase<CompositeStore<CompositeKeys>>(fixture);

public sealed class SplitCompositeKeys(CompositeStore<SplitCompositeKeys> fixture)
    : CompositeKeysSplitQueryRelationalTestBase<CompositeStore<SplitCompositeKeys>>(fixture);

public sealed class NorthwindFilters(NorthwindFilters.Store fixture)
    : NorthwindQueryFiltersQueryTestBase<NorthwindFilters.Store>(fixture)
{
    public sealed class Store : NorthwindQueryRelationalFixture<NorthwindQueryFiltersCustomizer>
    {
        protected override string StoreName => nameof(NorthwindFilters);
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
        protected override Type ContextType => typeof(ZoneTreeNorthwindContext);
    }
}

public sealed class QueryFilters(QueryFilters.Store fixture) : QueryFilterFuncletizationTestBase<QueryFilters.Store>(fixture)
{
    public sealed class Store : QueryFilterFuncletizationRelationalFixture
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    }
}

public sealed class AdHocFilters(NonSharedFixture fixture) : AdHocQueryFiltersQueryRelationalTestBase(fixture)
{
#if NET10_0
    protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
#else
    protected override ITestStoreFactory NonSharedTestStoreFactory => StoreFactory.Instance;
#endif
}
