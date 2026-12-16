using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.TestModels.Northwind;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Xunit;
using static ZoneTree.Sql.EFCore.Specifications.QueryAssertions;

namespace ZoneTree.Sql.EFCore.Specifications;

public sealed class NorthwindTracking(NorthwindStore<NorthwindTracking> store)
    : NorthwindAsTrackingQueryTestBase<NorthwindStore<NorthwindTracking>>(store);

public sealed class NorthwindNoTracking(NorthwindStore<NorthwindNoTracking> store)
    : NorthwindAsNoTrackingQueryTestBase<NorthwindStore<NorthwindNoTracking>>(store);

public sealed class NorthwindChangeTracking(NorthwindStore<NorthwindChangeTracking> store)
    : NorthwindChangeTrackingQueryTestBase<NorthwindStore<NorthwindChangeTracking>>(store)
{
    protected override NorthwindContext CreateNoTrackingContext()
        => new ZoneTreeNorthwindContext(new DbContextOptionsBuilder(Fixture.CreateOptions())
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking).Options);
}

public sealed class NorthwindNoTrackingIncludes(NorthwindStore<NorthwindNoTrackingIncludes> store)
    : NorthwindIncludeNoTrackingQueryTestBase<NorthwindStore<NorthwindNoTrackingIncludes>>(store)
{
    public override Task Filtered_include_with_multiple_ordering(bool async)
        => RequiresApply(() => base.Filtered_include_with_multiple_ordering(async), "OUTER");

    public override Task Include_collection_with_cross_apply_with_filter(bool async)
        => RequiresApply(() => base.Include_collection_with_cross_apply_with_filter(async), "CROSS");

    public override Task Include_collection_with_outer_apply_with_filter(bool async)
        => RequiresApply(() => base.Include_collection_with_outer_apply_with_filter(async), "OUTER");

    public override Task Include_collection_with_outer_apply_with_filter_non_equality(bool async)
        => RequiresApply(() => base.Include_collection_with_outer_apply_with_filter_non_equality(async), "OUTER");

    public override async Task Include_collection_with_last_no_orderby(bool async)
        => Assert.Equal(RelationalStrings.LastUsedWithoutOrderBy(nameof(Enumerable.Last)),
            (await Assert.ThrowsAsync<InvalidOperationException>(() => base.Include_collection_with_last_no_orderby(async))).Message);
}

public abstract class FindSuite<TStore>(TStore fixture) : FindTestBase<TStore>(fixture)
    where TStore : FindSuite<TStore>.KeyStore
{
    public abstract class KeyStore : FindFixtureBase
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
        protected override string StoreName => typeof(TStore).FullName!;

        protected override void OnModelCreating(ModelBuilder builder, DbContext context)
        {
            base.OnModelCreating(builder, context);
            // Give each owned collection a single key. The default composite
            // key cannot generate the element's integer component.
            builder.Entity<IntKey>().OwnsOne(e => e.OwnedReference, reference =>
            {
                reference.OwnsOne(e => e.NestedOwned);
                reference.OwnsMany(e => e.NestedOwnedCollection).ToTable("NestedReferenceItems").HasKey(e => e.Prop);
            });
            builder.Entity<IntKey>().OwnsMany(e => e.OwnedCollection, items =>
            {
                items.ToTable("Items").HasKey(e => e.Prop);
                items.OwnsOne(e => e.NestedOwned);
                items.OwnsMany(e => e.NestedOwnedCollection).ToTable("NestedItems").HasKey(e => e.Prop);
            });
        }
    }
}

public sealed class FindViaSet(FindViaSet.Store store) : FindSuite<FindViaSet.Store>(store)
{
    protected override TestFinder Finder { get; } = new FindViaSetFinder();
    public sealed class Store : KeyStore;
}

public sealed class FindViaContext(FindViaContext.Store store) : FindSuite<FindViaContext.Store>(store)
{
    protected override TestFinder Finder { get; } = new FindViaContextFinder();
    public sealed class Store : KeyStore;
}

public sealed class FindByType(FindByType.Store store) : FindSuite<FindByType.Store>(store)
{
    protected override TestFinder Finder { get; } = new FindViaNonGenericContextFinder();
    public sealed class Store : KeyStore;
}
