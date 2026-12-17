using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.TestModels.InheritanceModel;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Xunit;
using static ZoneTree.Sql.EFCore.Specifications.QueryAssertions;
#if NET11_0_OR_GREATER
using Microsoft.EntityFrameworkCore.Query.Inheritance;
#endif

namespace ZoneTree.Sql.EFCore.Specifications.Integrity;

internal static class InheritanceFilters
{
    internal static async Task AssertIncludedAnimals(InheritanceQueryFixtureBase fixture)
    {
        await using var context = fixture.CreateContext();
        var countries = context.Set<Country>().AsNoTracking().Include(c => c.Animals).OrderBy(c => c.Id);

        static void HasKiwi(Country country) => Assert.IsType<Kiwi>(Assert.Single(country.Animals));
        static void HasEagle(Country country) => Assert.IsType<Eagle>(Assert.Single(country.Animals));
        static void Empty(Country country) => Assert.Empty(country.Animals);

        Assert.Collection(await countries.ToListAsync(), HasKiwi, Empty);
        Assert.Collection(await countries.IgnoreQueryFilters().ToListAsync(), HasKiwi, HasEagle);
        Assert.Collection(await countries.ToListAsync(), HasKiwi, Empty);
        Assert.Empty(context.ChangeTracker.Entries());
    }
}

public sealed class TPHFilters(TPHFilters.Store fixture)
    : FiltersInheritanceQueryTestBase<TPHFilters.Store>(fixture)
{
    [Fact]
    public Task Ignoring_filters_on_an_include_does_not_affect_later_queries()
        => InheritanceFilters.AssertIncludedAnimals(Fixture);

    public sealed class Store : TPHInheritanceQueryFixture
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
        protected override string StoreName => nameof(TPHFilters);
        public override bool EnableFilters => true;
    }
}

public sealed class TPTFilters(TPTFilters.Store fixture)
    : TPTFiltersInheritanceQueryTestBase<TPTFilters.Store>(fixture)
{
    [Fact]
    public Task Ignoring_filters_on_an_include_does_not_affect_later_queries()
        => InheritanceFilters.AssertIncludedAnimals(Fixture);

    public sealed class Store : TPTInheritanceQueryFixture
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
        protected override string StoreName => nameof(TPTFilters);
        public override bool EnableFilters => true;
    }
}

public sealed class TPCFilters(TPCFilters.Store fixture)
    : TPCFiltersInheritanceQueryTestBase<TPCFilters.Store>(fixture)
{
    [Fact]
    public Task Ignoring_filters_on_an_include_does_not_affect_later_queries()
        => InheritanceFilters.AssertIncludedAnimals(Fixture);

    public sealed class Store : TPCInheritanceQueryFixture
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
        protected override string StoreName => nameof(TPCFilters);
        public override bool EnableFilters => true;
        public override bool UseGeneratedKeys => false;
    }
}

public sealed class TPTRelationships(TPTRelationships.Store fixture)
    : TPTRelationshipsQueryTestBase<TPTRelationships.Store>(fixture)
{
    public sealed class Store : TPTRelationshipsQueryRelationalFixture
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    }
}

public sealed class TPTManyToManyStore<TSuite> : TPTManyToManyQueryRelationalFixture
{
    protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    protected override string StoreName => typeof(TSuite).Name;

    public override DbContextOptionsBuilder AddOptions(DbContextOptionsBuilder builder)
    {
        if (typeof(TSuite) == typeof(TPTManyToManySplit) || typeof(TSuite) == typeof(TPTManyToManySplitNoTracking))
            new ZoneTreeSqlDbContextOptionsBuilder(builder).UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery);
        return base.AddOptions(builder);
    }
}

public sealed class TPTManyToMany(TPTManyToManyStore<TPTManyToMany> fixture)
    : TPTManyToManyQueryRelationalTestBase<TPTManyToManyStore<TPTManyToMany>>(fixture)
{
    public override Task Filtered_include_skip_navigation_order_by_skip_take_then_include_skip_navigation_where(bool async)
        => RequiresApply(() => base.Filtered_include_skip_navigation_order_by_skip_take_then_include_skip_navigation_where(async), "OUTER");

    public override Task Filtered_include_skip_navigation_order_by_skip_take_then_include_skip_navigation_where_EF_Property(bool async)
        => RequiresApply(() => base.Filtered_include_skip_navigation_order_by_skip_take_then_include_skip_navigation_where_EF_Property(async), "OUTER");
}

public sealed class TPTManyToManyNoTracking(TPTManyToManyStore<TPTManyToManyNoTracking> fixture)
    : TPTManyToManyNoTrackingQueryRelationalTestBase<TPTManyToManyStore<TPTManyToManyNoTracking>>(fixture)
{
    public override Task Filtered_include_skip_navigation_order_by_skip_take_then_include_skip_navigation_where(bool async)
        => RequiresApply(() => base.Filtered_include_skip_navigation_order_by_skip_take_then_include_skip_navigation_where(async), "OUTER");

    public override Task Filtered_include_skip_navigation_order_by_skip_take_then_include_skip_navigation_where_EF_Property(bool async)
        => RequiresApply(() => base.Filtered_include_skip_navigation_order_by_skip_take_then_include_skip_navigation_where_EF_Property(async), "OUTER");

    [Fact]
    public async Task Reusing_a_query_plan_preserves_the_derived_types_in_filtered_includes()
    {
        // A previous engine version overwrote the discriminator CASE constants
        // while expanding a projection. The first execution returned the right types.
        await base.Filtered_then_include_skip_navigation_where(true);
        await base.Filtered_then_include_skip_navigation_where(true);
    }
}

public sealed class TPTManyToManySplit(TPTManyToManyStore<TPTManyToManySplit> fixture)
    : TPTManyToManyQueryRelationalTestBase<TPTManyToManyStore<TPTManyToManySplit>>(fixture);

public sealed class TPTManyToManySplitNoTracking(TPTManyToManyStore<TPTManyToManySplitNoTracking> fixture)
    : TPTManyToManyNoTrackingQueryRelationalTestBase<TPTManyToManyStore<TPTManyToManySplitNoTracking>>(fixture);

public sealed class TPCRelationships(TPCRelationships.Store fixture)
    : TPCRelationshipsQueryTestBase<TPCRelationships.Store>(fixture)
{
    public sealed class Store : TPCRelationshipsQueryRelationalFixture
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    }
}

public sealed class TPCManyToManyStore<TSuite> : TPCManyToManyQueryRelationalFixture
{
    protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    protected override string StoreName => typeof(TSuite).Name;

    public override DbContextOptionsBuilder AddOptions(DbContextOptionsBuilder builder)
    {
        if (typeof(TSuite) == typeof(TPCManyToManySplit) || typeof(TSuite) == typeof(TPCManyToManySplitNoTracking))
            new ZoneTreeSqlDbContextOptionsBuilder(builder).UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery);
        return base.AddOptions(builder);
    }
}

public sealed class TPCManyToMany(TPCManyToManyStore<TPCManyToMany> fixture)
    : TPCManyToManyQueryRelationalTestBase<TPCManyToManyStore<TPCManyToMany>>(fixture)
{
    public override Task Filtered_include_skip_navigation_order_by_skip_take_then_include_skip_navigation_where(bool async)
        => RequiresApply(() => base.Filtered_include_skip_navigation_order_by_skip_take_then_include_skip_navigation_where(async), "OUTER");

    public override Task Filtered_include_skip_navigation_order_by_skip_take_then_include_skip_navigation_where_EF_Property(bool async)
        => RequiresApply(() => base.Filtered_include_skip_navigation_order_by_skip_take_then_include_skip_navigation_where_EF_Property(async), "OUTER");
}

public sealed class TPCManyToManyNoTracking(TPCManyToManyStore<TPCManyToManyNoTracking> fixture)
    : TPCManyToManyNoTrackingQueryRelationalTestBase<TPCManyToManyStore<TPCManyToManyNoTracking>>(fixture)
{
    public override Task Filtered_include_skip_navigation_order_by_skip_take_then_include_skip_navigation_where(bool async)
        => RequiresApply(() => base.Filtered_include_skip_navigation_order_by_skip_take_then_include_skip_navigation_where(async), "OUTER");

    public override Task Filtered_include_skip_navigation_order_by_skip_take_then_include_skip_navigation_where_EF_Property(bool async)
        => RequiresApply(() => base.Filtered_include_skip_navigation_order_by_skip_take_then_include_skip_navigation_where_EF_Property(async), "OUTER");
}

public sealed class TPCManyToManySplit(TPCManyToManyStore<TPCManyToManySplit> fixture)
    : TPCManyToManyQueryRelationalTestBase<TPCManyToManyStore<TPCManyToManySplit>>(fixture);

public sealed class TPCManyToManySplitNoTracking(TPCManyToManyStore<TPCManyToManySplitNoTracking> fixture)
    : TPCManyToManyNoTrackingQueryRelationalTestBase<TPCManyToManyStore<TPCManyToManySplitNoTracking>>(fixture);
