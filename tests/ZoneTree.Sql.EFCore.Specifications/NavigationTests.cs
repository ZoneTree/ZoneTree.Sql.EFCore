using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.TestModels.ComplexNavigationsModel;
using Microsoft.EntityFrameworkCore.TestUtilities;
using static ZoneTree.Sql.EFCore.Specifications.QueryAssertions;

namespace ZoneTree.Sql.EFCore.Specifications;

public sealed class NorthwindIncludes(NorthwindStore<NorthwindIncludes> store)
    : NorthwindIncludeQueryRelationalTestBase<NorthwindStore<NorthwindIncludes>>(store)
{
    public override Task Include_collection_with_cross_apply_with_filter(bool async)
        => RequiresApply(() => base.Include_collection_with_cross_apply_with_filter(async), "CROSS");

    public override Task Include_collection_with_outer_apply_with_filter(bool async)
        => RequiresApply(() => base.Include_collection_with_outer_apply_with_filter(async), "OUTER");

    public override Task Include_collection_with_outer_apply_with_filter_non_equality(bool async)
        => RequiresApply(() => base.Include_collection_with_outer_apply_with_filter_non_equality(async), "OUTER");

    public override Task Filtered_include_with_multiple_ordering(bool async)
        => RequiresApply(() => base.Filtered_include_with_multiple_ordering(async), "OUTER");
}

public sealed class NorthwindNavigations(NorthwindStore<NorthwindNavigations> store)
    : NorthwindNavigationsQueryRelationalTestBase<NorthwindStore<NorthwindNavigations>>(store);

public sealed class ComplexNavigations(ComplexNavigations.Store store)
    : ComplexNavigationsQueryRelationalTestBase<ComplexNavigations.Store>(store)
{
    public sealed class Store : ComplexNavigationsQueryRelationalFixtureBase
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    }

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
