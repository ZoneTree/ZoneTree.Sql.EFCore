using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.TestModels.ComplexNavigationsModel;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Xunit;
using static ZoneTree.Sql.EFCore.Specifications.QueryAssertions;
#if NET11_0_OR_GREATER
using Microsoft.EntityFrameworkCore.Query.Inheritance;
#endif

namespace ZoneTree.Sql.EFCore.Specifications;

public sealed class AdvancedMappings(NonSharedFixture fixture) : AdHocAdvancedMappingsQueryRelationalTestBase(fixture)
{
#if NET10_0
    protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
#else
    protected override ITestStoreFactory NonSharedTestStoreFactory => StoreFactory.Instance;
#endif
}

public sealed class OptionalDependents(OptionalDependents.Store fixture) : OptionalDependentQueryTestBase<OptionalDependents.Store>(fixture)
{
    public sealed class Store : OptionalDependentQueryFixtureBase
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    }
}

public sealed class OwnedEntities(NonSharedFixture fixture) : OwnedEntityQueryRelationalTestBase(fixture)
{
    // The base assertions depend on a particular child order. Include it
    // explicitly so the same projection is deterministic on both stores.
    public override async Task Correlated_subquery_with_owned_navigation_being_compared_to_null_works()
    {
#if NET10_0
        var factory = await InitializeAsync<Context13157>(seed: c => c.SeedAsync());
        using var context = factory.CreateContext();
#else
        var factory = await InitializeNonSharedTest<Context13157>(seed: c => c.SeedAsync());
        using var context = factory.CreateDbContext();
#endif
        var partners = context.Partners.Select(p => new
        {
            Addresses = p.Addresses.OrderBy(a => a.Id).Select(a => new
            {
                Turnovers = a.Turnovers == null ? null : new { a.Turnovers.AmountIn }
            }).ToList()
        }).ToList();

        Assert.Collection(Assert.Single(partners).Addresses,
            first => Assert.Equal(10, first.Turnovers?.AmountIn),
            second => Assert.Null(second.Turnovers));
    }

#if NET10_0
    public override async Task Projecting_correlated_collection_property_for_owned_entity(bool async)
    {
        var factory = await InitializeAsync<Context18582>(seed: c => c.SeedAsync());
        using var context = factory.CreateContext();
        var query = context.Warehouses.Select(w => new Context18582.WarehouseModel
        {
            WarehouseCode = w.WarehouseCode,
            DestinationCountryCodes = w.DestinationCountries.OrderBy(c => c.Id).Select(c => c.CountryCode).ToArray()
        }).AsNoTracking();
        var warehouse = Assert.Single(async ? await query.ToListAsync() : query.ToList());
        Assert.Equal("W001", warehouse.WarehouseCode);
        Assert.Equal(["US", "CA"], warehouse.DestinationCountryCodes);
    }

    protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
#else
    protected override ITestStoreFactory NonSharedTestStoreFactory => StoreFactory.Instance;
#endif
}

public sealed class OwnedQueries(OwnedQueries.Store fixture) : OwnedQueryRelationalTestBase<OwnedQueries.Store>(fixture)
{
    public sealed class Store : RelationalOwnedQueryFixture
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    }
}

public sealed class SharedTypeQueries(NonSharedFixture fixture) : SharedTypeQueryRelationalTestBase(fixture)
{
#if NET10_0
    protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
#else
    protected override ITestStoreFactory NonSharedTestStoreFactory => StoreFactory.Instance;
#endif
}

public sealed class SharedNavigationStore<TSuite> : ComplexNavigationsSharedTypeQueryRelationalFixtureBase
{
    protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    protected override string StoreName => typeof(TSuite).Name;
}

public sealed class SharedNavigations(SharedNavigationStore<SharedNavigations> fixture)
    : ComplexNavigationsSharedTypeQueryRelationalTestBase<SharedNavigationStore<SharedNavigations>>(fixture)
{
    // Ordering only the outer collection leaves the first child unspecified.
    public override Task SelectMany_subquery_with_custom_projection(bool async)
        => AssertQuery(async, ss => ss.Set<Level1>()
            .SelectMany(parent => parent.OneToMany_Optional1, (parent, child) => new { parent, child })
            .OrderBy(x => x.parent.Id).ThenBy(x => x.child.Id).Select(x => new { x.child.Name }).Take(1));

    public override Task GroupJoin_client_method_in_OrderBy(bool async)
        => AssertTranslationFailed(() => base.GroupJoin_client_method_in_OrderBy(async));

    public override Task Multiple_select_many_in_projection(bool async)
        => RequiresApply(() => base.Multiple_select_many_in_projection(async), "OUTER");

    public override Task Single_select_many_in_projection_with_take(bool async)
        => RequiresApply(() => base.Single_select_many_in_projection_with_take(async), "OUTER");

    public override Task Let_let_contains_from_outer_let(bool async)
        => RequiresApply(() => base.Let_let_contains_from_outer_let(async), "OUTER");

    public override Task Correlated_projection_with_first(bool async)
        => RequiresApply(() => base.Correlated_projection_with_first(async), "OUTER");

    public override Task Prune_does_not_throw_null_ref(bool async)
        => RequiresApply(() => base.Prune_does_not_throw_null_ref(async), "CROSS");

    public override Task Nested_SelectMany_correlated_with_join_table_correctly_translated_to_apply(bool async)
        => RequiresApply(() => base.Nested_SelectMany_correlated_with_join_table_correctly_translated_to_apply(async), "CROSS");

    public override Task Join_with_result_selector_returning_queryable_throws_validation_error(bool async)
        => AssertInvalidMaterializationType(
            () => base.Join_with_result_selector_returning_queryable_throws_validation_error(async), "IQueryable<Level3>");
}

public sealed class SharedCollections(SharedNavigationStore<SharedCollections> fixture)
    : ComplexNavigationsCollectionsSharedTypeQueryRelationalTestBase<SharedNavigationStore<SharedCollections>>(fixture)
{
    public override Task Complex_query_with_let_collection_projection_FirstOrDefault(bool async)
        => RequiresApply(() => base.Complex_query_with_let_collection_projection_FirstOrDefault(async), "OUTER");

    public override Task Complex_query_with_let_collection_projection_FirstOrDefault_with_ToList_on_inner_and_outer(bool async)
        => RequiresApply(() => base.Complex_query_with_let_collection_projection_FirstOrDefault_with_ToList_on_inner_and_outer(async), "OUTER");

    public override Task Filtered_include_Skip_Take_with_another_Skip_Take_on_top_level(bool async)
        => RequiresApply(() => base.Filtered_include_Skip_Take_with_another_Skip_Take_on_top_level(async), "OUTER");

    public override Task Filtered_include_Take_with_another_Take_on_top_level(bool async)
        => RequiresApply(() => base.Filtered_include_Take_with_another_Take_on_top_level(async), "OUTER");

    public override Task Filtered_include_after_different_filtered_include_different_level(bool async)
        => RequiresApply(() => base.Filtered_include_after_different_filtered_include_different_level(async), "OUTER");

    public override Task Filtered_include_and_non_filtered_include_followed_by_then_include_on_same_navigation(bool async)
        => RequiresApply(() => base.Filtered_include_and_non_filtered_include_followed_by_then_include_on_same_navigation(async), "OUTER");

    public override Task Filtered_include_complex_three_level_with_middle_having_filter1(bool async)
        => RequiresApply(() => base.Filtered_include_complex_three_level_with_middle_having_filter1(async), "OUTER");

    public override Task Filtered_include_complex_three_level_with_middle_having_filter2(bool async)
        => RequiresApply(() => base.Filtered_include_complex_three_level_with_middle_having_filter2(async), "OUTER");

    public override Task Filtered_include_multiple_multi_level_includes_with_first_level_using_filter_include_on_one_of_the_chains_only(bool async)
        => RequiresApply(() => base.Filtered_include_multiple_multi_level_includes_with_first_level_using_filter_include_on_one_of_the_chains_only(async), "OUTER");

    public override Task Filtered_include_same_filter_set_on_same_navigation_twice_followed_by_ThenIncludes(bool async)
        => RequiresApply(() => base.Filtered_include_same_filter_set_on_same_navigation_twice_followed_by_ThenIncludes(async), "OUTER");

    public override Task Filtered_include_with_Take_without_order_by_followed_by_ThenInclude_and_FirstOrDefault_on_top_level(bool async)
        => RequiresApply(() => base.Filtered_include_with_Take_without_order_by_followed_by_ThenInclude_and_FirstOrDefault_on_top_level(async), "OUTER");

    public override Task Filtered_include_with_Take_without_order_by_followed_by_ThenInclude_and_unordered_Take_on_top_level(bool async)
        => RequiresApply(() => base.Filtered_include_with_Take_without_order_by_followed_by_ThenInclude_and_unordered_Take_on_top_level(async), "OUTER");

    public override Task Projecting_collection_after_optional_reference_correlated_with_parent(bool async)
        => RequiresApply(() => base.Projecting_collection_after_optional_reference_correlated_with_parent(async), "OUTER");

    public override Task Projecting_collection_with_group_by_after_optional_reference_correlated_with_parent(bool async)
        => RequiresApply(() => base.Projecting_collection_with_group_by_after_optional_reference_correlated_with_parent(async), "OUTER");

    public override Task SelectMany_with_predicate_and_DefaultIfEmpty_projecting_root_collection_element_and_another_collection(bool async)
        => RequiresApply(() => base.SelectMany_with_predicate_and_DefaultIfEmpty_projecting_root_collection_element_and_another_collection(async), "OUTER");

    public override Task Skip_Take_Distinct_on_grouping_element(bool async)
        => RequiresApply(() => base.Skip_Take_Distinct_on_grouping_element(async), "OUTER");

    public override Task Skip_Take_Select_collection_Skip_Take(bool async)
        => RequiresApply(() => base.Skip_Take_Select_collection_Skip_Take(async), "OUTER");

    public override Task Skip_Take_on_grouping_element_inside_collection_projection(bool async)
        => RequiresApply(() => base.Skip_Take_on_grouping_element_inside_collection_projection(async), "OUTER");

    public override Task Skip_Take_on_grouping_element_with_collection_include(bool async)
        => RequiresApply(() => base.Skip_Take_on_grouping_element_with_collection_include(async), "OUTER");

    public override Task Skip_Take_on_grouping_element_with_reference_include(bool async)
        => RequiresApply(() => base.Skip_Take_on_grouping_element_with_reference_include(async), "OUTER");

    public override Task Take_Select_collection_Take(bool async)
        => RequiresApply(() => base.Take_Select_collection_Take(async), "OUTER");
}

public sealed class SplitSharedCollections(SharedNavigationStore<SplitSharedCollections> fixture)
    : ComplexNavigationsCollectionsSplitSharedTypeQueryRelationalTestBase<SharedNavigationStore<SplitSharedCollections>>(fixture)
{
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

    public override Task Filtered_include_same_filter_set_on_same_navigation_twice_followed_by_ThenIncludes(bool async)
        => RequiresApply(() => base.Filtered_include_same_filter_set_on_same_navigation_twice_followed_by_ThenIncludes(async), "CROSS");

    public override Task Filtered_include_with_Take_without_order_by_followed_by_ThenInclude_and_FirstOrDefault_on_top_level(bool async)
        => RequiresApply(() => base.Filtered_include_with_Take_without_order_by_followed_by_ThenInclude_and_FirstOrDefault_on_top_level(async), "CROSS");

    public override Task Filtered_include_with_Take_without_order_by_followed_by_ThenInclude_and_unordered_Take_on_top_level(bool async)
        => RequiresApply(() => base.Filtered_include_with_Take_without_order_by_followed_by_ThenInclude_and_unordered_Take_on_top_level(async), "CROSS");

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
}

#if NET11_0_OR_GREATER
public sealed class TPHInheritedJson(TPHInheritedJson.Store fixture, ITestOutputHelper output)
    : TPHInheritanceJsonQueryRelationalTestBase<TPHInheritedJson.Store>(fixture, output)
{
    public sealed class Store : TPHInheritanceJsonQueryRelationalFixtureBase
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
        protected override string StoreName => nameof(TPHInheritedJson);
    }
}

public sealed class TPTInheritedJson(TPTInheritedJson.Store fixture, ITestOutputHelper output)
    : TPTInheritanceJsonQueryRelationalTestBase<TPTInheritedJson.Store>(fixture, output)
{
    public sealed class Store : TPTInheritanceJsonQueryRelationalFixtureBase
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
        protected override string StoreName => nameof(TPTInheritedJson);
    }
}

public sealed class TPCInheritedJson(TPCInheritedJson.Store fixture, ITestOutputHelper output)
    : TPCInheritanceJsonQueryRelationalTestBase<TPCInheritedJson.Store>(fixture, output)
{
    public sealed class Store : TPCInheritanceJsonQueryRelationalFixtureBase
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
        protected override string StoreName => nameof(TPCInheritedJson);
        public override bool UseGeneratedKeys => false;
    }
}

public sealed class TPHInheritedTableSplitting(TPHInheritedTableSplitting.Store fixture, ITestOutputHelper output)
    : TPHInheritanceTableSplittingQueryRelationalTestBase<TPHInheritedTableSplitting.Store>(fixture, output)
{
    public sealed class Store : TPHInheritanceQueryFixture
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
        protected override string StoreName => nameof(TPHInheritedTableSplitting);
    }
}

public sealed class TPTInheritedTableSplitting(TPTInheritedTableSplitting.Store fixture, ITestOutputHelper output)
    : TPTInheritanceTableSplittingQueryRelationalTestBase<TPTInheritedTableSplitting.Store>(fixture, output)
{
    public sealed class Store : TPTInheritanceQueryFixture
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
        protected override string StoreName => nameof(TPTInheritedTableSplitting);
    }
}

public sealed class TPCInheritedTableSplitting(TPCInheritedTableSplitting.Store fixture, ITestOutputHelper output)
    : TPCInheritanceTableSplittingQueryRelationalTestBase<TPCInheritedTableSplitting.Store>(fixture, output)
{
    public sealed class Store : TPCInheritanceQueryFixture
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
        protected override string StoreName => nameof(TPCInheritedTableSplitting);
        public override bool UseGeneratedKeys => false;
    }
}

#endif
