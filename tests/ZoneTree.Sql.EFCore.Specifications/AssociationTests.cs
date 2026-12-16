using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query.Associations;
using Microsoft.EntityFrameworkCore.Query.Associations.ComplexJson;
using Microsoft.EntityFrameworkCore.Query.Associations.ComplexTableSplitting;
using Microsoft.EntityFrameworkCore.Query.Associations.Navigations;
using Microsoft.EntityFrameworkCore.Query.Associations.OwnedJson;
using Microsoft.EntityFrameworkCore.Query.Associations.OwnedNavigations;
using Microsoft.EntityFrameworkCore.Query.Associations.OwnedTableSplitting;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Xunit;
using static ZoneTree.Sql.EFCore.Specifications.QueryAssertions;
#if NET10_0
using Xunit.Abstractions;
#endif

namespace ZoneTree.Sql.EFCore.Specifications.Associations;

public sealed class ComplexJsonStore : ComplexJsonRelationalFixtureBase
{
    protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    protected override bool RecreateStore => true;
}

public sealed class ComplexJsonBulkUpdate(ComplexJsonStore fixture, ITestOutputHelper output)
    : ComplexJsonBulkUpdateRelationalTestBase<ComplexJsonStore>(fixture, output);

public sealed class ComplexJsonCollection(ComplexJsonStore fixture, ITestOutputHelper output)
    : ComplexJsonCollectionRelationalTestBase<ComplexJsonStore>(fixture, output);

public sealed class ComplexJsonMiscellaneous(ComplexJsonStore fixture, ITestOutputHelper output)
    : ComplexJsonMiscellaneousRelationalTestBase<ComplexJsonStore>(fixture, output);

public sealed class ComplexJsonPrimitiveCollection(ComplexJsonStore fixture, ITestOutputHelper output)
    : ComplexJsonPrimitiveCollectionRelationalTestBase<ComplexJsonStore>(fixture, output);

public sealed class ComplexJsonProjection(ComplexJsonStore fixture, ITestOutputHelper output)
    : ComplexJsonProjectionRelationalTestBase<ComplexJsonStore>(fixture, output);

public sealed class ComplexJsonSetOperations(ComplexJsonStore fixture, ITestOutputHelper output)
    : ComplexJsonSetOperationsRelationalTestBase<ComplexJsonStore>(fixture, output);

public sealed class ComplexJsonStructuralEquality(ComplexJsonStore fixture, ITestOutputHelper output)
    : ComplexJsonStructuralEqualityRelationalTestBase<ComplexJsonStore>(fixture, output);

public sealed class ComplexTableSplittingStore : ComplexTableSplittingRelationalFixtureBase
{
    protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    protected override bool RecreateStore => true;
}

public sealed class ComplexTableSplittingBulkUpdate(ComplexTableSplittingStore fixture, ITestOutputHelper output)
    : ComplexTableSplittingBulkUpdateRelationalTestBase<ComplexTableSplittingStore>(fixture, output);

public sealed class ComplexTableSplittingMiscellaneous(ComplexTableSplittingStore fixture, ITestOutputHelper output)
    : ComplexTableSplittingMiscellaneousRelationalTestBase<ComplexTableSplittingStore>(fixture, output);

public sealed class ComplexTableSplittingPrimitiveCollection(ComplexTableSplittingStore fixture, ITestOutputHelper output)
    : ComplexTableSplittingPrimitiveCollectionRelationalTestBase<ComplexTableSplittingStore>(fixture, output);

public sealed class ComplexTableSplittingProjection(ComplexTableSplittingStore fixture, ITestOutputHelper output)
    : ComplexTableSplittingProjectionRelationalTestBase<ComplexTableSplittingStore>(fixture, output);

public sealed class ComplexTableSplittingStructuralEquality(ComplexTableSplittingStore fixture, ITestOutputHelper output)
    : ComplexTableSplittingStructuralEqualityRelationalTestBase<ComplexTableSplittingStore>(fixture, output);

public sealed class NavigationsStore : NavigationsRelationalFixtureBase
{
    protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    protected override bool RecreateStore => true;
}

#if NET11_0_OR_GREATER
public sealed class NavigationsBulkUpdate(NavigationsStore fixture, ITestOutputHelper output)
    : NavigationsBulkUpdateRelationalTestBase<NavigationsStore>(fixture, output)
{
    private static async Task ForeignKeyViolation(Func<Task> delete)
        => Assert.Equal(ZoneTreeSqlErrorCode.Constraint, (await Assert.ThrowsAsync<ZoneTreeSqlException>(delete)).Code);

    private static async Task InvalidSetter(Func<Task> update)
        => Assert.Contains("could not be translated", (await Assert.ThrowsAsync<InvalidOperationException>(update)).Message);

    // Seven roots have distinct required associates. Skipping one leaves six.
    public override Task Update_property_on_projected_associate_with_OrderBy_Skip()
        => AssertUpdate(
            ss => ss.Set<RootEntity>().Select(r => r.RequiredAssociate).OrderBy(a => a.String).Skip(1),
            a => a, setters => setters.SetProperty(a => a.String, "foo_updated"),
            rowsAffectedCount: Fixture.Data.RootEntities.Count - 1);

    public override Task Delete_entity_with_associations()
        => ForeignKeyViolation(base.Delete_entity_with_associations);

    public override Task Delete_optional_associate()
        => ForeignKeyViolation(base.Delete_optional_associate);

    public override Task Delete_required_associate()
        => ForeignKeyViolation(base.Delete_required_associate);

    public override Task Update_associate_to_another_associate()
        => InvalidSetter(base.Update_associate_to_another_associate);

    public override Task Update_associate_to_inline()
        => InvalidSetter(base.Update_associate_to_inline);

    public override Task Update_associate_to_inline_with_lambda()
        => InvalidSetter(base.Update_associate_to_inline_with_lambda);

    public override Task Update_associate_to_null()
        => InvalidSetter(base.Update_associate_to_null);

    public override Task Update_associate_to_null_parameter()
        => InvalidSetter(base.Update_associate_to_null_parameter);

    public override Task Update_associate_to_null_with_lambda()
        => InvalidSetter(base.Update_associate_to_null_with_lambda);

    public override Task Update_associate_to_parameter()
        => InvalidSetter(base.Update_associate_to_parameter);

    public override Task Update_collection_referencing_the_original_collection()
        => InvalidSetter(base.Update_collection_referencing_the_original_collection);

    public override Task Update_collection_to_parameter()
        => InvalidSetter(base.Update_collection_to_parameter);

    public override Task Update_inside_structural_collection()
        => InvalidSetter(base.Update_inside_structural_collection);

    public override Task Update_multiple_projected_associates_via_anonymous_type()
        => InvalidSetter(base.Update_multiple_projected_associates_via_anonymous_type);

    public override Task Update_multiple_properties_inside_associates_and_on_entity_type()
        => InvalidSetter(base.Update_multiple_properties_inside_associates_and_on_entity_type);

    public override Task Update_nested_associate_to_another_nested_associate()
        => InvalidSetter(base.Update_nested_associate_to_another_nested_associate);

    public override Task Update_nested_associate_to_inline_with_lambda()
        => InvalidSetter(base.Update_nested_associate_to_inline_with_lambda);

    public override Task Update_nested_associate_to_parameter()
        => InvalidSetter(base.Update_nested_associate_to_parameter);

    public override Task Update_nested_collection_to_another_nested_collection()
        => InvalidSetter(base.Update_nested_collection_to_another_nested_collection);

    public override Task Update_nested_collection_to_inline_with_lambda()
        => InvalidSetter(base.Update_nested_collection_to_inline_with_lambda);

    public override Task Update_nested_collection_to_parameter()
        => InvalidSetter(base.Update_nested_collection_to_parameter);

    public override Task Update_primitive_collection_to_another_collection()
        => InvalidSetter(base.Update_primitive_collection_to_another_collection);
}
#endif

public sealed class NavigationsCollection(NavigationsStore fixture, ITestOutputHelper output)
    : NavigationsCollectionRelationalTestBase<NavigationsStore>(fixture, output)
{
    public override Task Distinct_projected(QueryTrackingBehavior tracking)
        => RequiresApply(() => AssertQuery(
            ss => ss.Set<RootEntity>().OrderBy(e => e.Id).Select(e => e.AssociateCollection.Distinct().ToList()),
            assertOrder: true, queryTrackingBehavior: tracking), "OUTER");
}

public sealed class NavigationsInclude(NavigationsStore fixture, ITestOutputHelper output)
    : NavigationsIncludeRelationalTestBase<NavigationsStore>(fixture, output);

public sealed class NavigationsMiscellaneous(NavigationsStore fixture, ITestOutputHelper output)
    : NavigationsMiscellaneousRelationalTestBase<NavigationsStore>(fixture, output);

public sealed class NavigationsPrimitiveCollection(NavigationsStore fixture, ITestOutputHelper output)
    : NavigationsPrimitiveCollectionRelationalTestBase<NavigationsStore>(fixture, output);

public sealed class NavigationsProjection(NavigationsStore fixture, ITestOutputHelper output)
    : NavigationsProjectionRelationalTestBase<NavigationsStore>(fixture, output);

public sealed class NavigationsSetOperations(NavigationsStore fixture, ITestOutputHelper output)
    : NavigationsSetOperationsRelationalTestBase<NavigationsStore>(fixture, output);

public sealed class NavigationsStructuralEquality(NavigationsStore fixture, ITestOutputHelper output)
    : NavigationsStructuralEqualityRelationalTestBase<NavigationsStore>(fixture, output);

public sealed class OwnedJsonStore : OwnedJsonRelationalFixtureBase
{
    protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    protected override bool RecreateStore => true;
}

public sealed class OwnedJsonBulkUpdate(OwnedJsonStore fixture, ITestOutputHelper output)
    : OwnedJsonBulkUpdateRelationalTestBase<OwnedJsonStore>(fixture, output);

public sealed class OwnedJsonCollection(OwnedJsonStore fixture, ITestOutputHelper output)
    : OwnedJsonCollectionRelationalTestBase<OwnedJsonStore>(fixture, output)
{
    public override Task Distinct_projected(QueryTrackingBehavior tracking)
        => RequiresApply(() => AssertQuery(
            ss => ss.Set<RootEntity>().OrderBy(e => e.Id).Select(e => e.AssociateCollection.Distinct().ToList()),
            assertOrder: true, queryTrackingBehavior: tracking), "OUTER");
}

public sealed class OwnedJsonMiscellaneous(OwnedJsonStore fixture, ITestOutputHelper output)
    : OwnedJsonMiscellaneousRelationalTestBase<OwnedJsonStore>(fixture, output);

public sealed class OwnedJsonPrimitiveCollection(OwnedJsonStore fixture, ITestOutputHelper output)
    : OwnedJsonPrimitiveCollectionRelationalTestBase<OwnedJsonStore>(fixture, output);

public sealed class OwnedJsonProjection(OwnedJsonStore fixture, ITestOutputHelper output)
    : OwnedJsonProjectionRelationalTestBase<OwnedJsonStore>(fixture, output);

public sealed class OwnedJsonStructuralEquality(OwnedJsonStore fixture, ITestOutputHelper output)
    : OwnedJsonStructuralEqualityRelationalTestBase<OwnedJsonStore>(fixture, output)
{
    public override async Task Associate_with_parameter_null()
    {
        AssociateType? other = null;
        await AssertQuery(s => s.Set<RootEntity>().Where(e => e.OptionalAssociate == other));
        await AssertQuery(s => s.Set<RootEntity>().Where(e => other != e.OptionalAssociate));

        NestedAssociateType? nested = null;
        await AssertQuery(s => s.Set<RootEntity>().Where(e => e.RequiredAssociate.OptionalNestedAssociate == nested));
        await AssertQuery(s => s.Set<RootEntity>().Where(e => nested != e.RequiredAssociate.OptionalNestedAssociate));
    }
}

public sealed class OwnedNavigationsStore : OwnedNavigationsRelationalFixtureBase
{
    protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    protected override bool RecreateStore => true;
}

public sealed class OwnedNavigationsCollection(OwnedNavigationsStore fixture, ITestOutputHelper output)
    : OwnedNavigationsCollectionRelationalTestBase<OwnedNavigationsStore>(fixture, output)
{
    public override Task Distinct_projected(QueryTrackingBehavior tracking)
        => RequiresApply(() => AssertQuery(
            ss => ss.Set<RootEntity>().OrderBy(e => e.Id).Select(e => e.AssociateCollection.Distinct().ToList()),
            assertOrder: true, queryTrackingBehavior: tracking), "OUTER");
}

public sealed class OwnedNavigationsMiscellaneous(OwnedNavigationsStore fixture, ITestOutputHelper output)
    : OwnedNavigationsMiscellaneousRelationalTestBase<OwnedNavigationsStore>(fixture, output);

public sealed class OwnedNavigationsPrimitiveCollection(OwnedNavigationsStore fixture, ITestOutputHelper output)
    : OwnedNavigationsPrimitiveCollectionRelationalTestBase<OwnedNavigationsStore>(fixture, output);

public sealed class OwnedNavigationsProjection(OwnedNavigationsStore fixture, ITestOutputHelper output)
    : OwnedNavigationsProjectionRelationalTestBase<OwnedNavigationsStore>(fixture, output);

public sealed class OwnedNavigationsSetOperations(OwnedNavigationsStore fixture, ITestOutputHelper output)
    : OwnedNavigationsSetOperationsRelationalTestBase<OwnedNavigationsStore>(fixture, output)
{
    public override Task Over_associate_collection_projected(QueryTrackingBehavior tracking)
        => RequiresApply(() => AssertQuery(
            ss => ss.Set<RootEntity>().Select(e => e.AssociateCollection.Where(a => a.Int == 8)
                .Concat(e.AssociateCollection.Where(a => a.String == "foo"))),
            queryTrackingBehavior: tracking), "OUTER");
}

public sealed class OwnedNavigationsStructuralEquality(OwnedNavigationsStore fixture, ITestOutputHelper output)
    : OwnedNavigationsStructuralEqualityRelationalTestBase<OwnedNavigationsStore>(fixture, output);

public sealed class OwnedTableSplittingStore : OwnedTableSplittingRelationalFixtureBase
{
    protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    protected override bool RecreateStore => true;
}

public sealed class OwnedTableSplittingMiscellaneous(OwnedTableSplittingStore fixture, ITestOutputHelper output)
    : OwnedTableSplittingMiscellaneousRelationalTestBase<OwnedTableSplittingStore>(fixture, output);

public sealed class OwnedTableSplittingPrimitiveCollection(OwnedTableSplittingStore fixture, ITestOutputHelper output)
    : OwnedTableSplittingPrimitiveCollectionRelationalTestBase<OwnedTableSplittingStore>(fixture, output);

public sealed class OwnedTableSplittingProjection(OwnedTableSplittingStore fixture, ITestOutputHelper output)
    : OwnedTableSplittingProjectionRelationalTestBase<OwnedTableSplittingStore>(fixture, output);

public sealed class OwnedTableSplittingStructuralEquality(OwnedTableSplittingStore fixture, ITestOutputHelper output)
    : OwnedTableSplittingStructuralEqualityRelationalTestBase<OwnedTableSplittingStore>(fixture, output);
