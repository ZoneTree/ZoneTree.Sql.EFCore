using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.BulkUpdates;
#if NET11_0_OR_GREATER
using Microsoft.EntityFrameworkCore.BulkUpdates.Inheritance;
#endif
using Microsoft.EntityFrameworkCore.TestModels.InheritanceModel;
using Microsoft.EntityFrameworkCore.TestUtilities;
#if NET11_0_OR_GREATER
using Xunit;
#else
using Xunit.Abstractions;
#endif

namespace ZoneTree.Sql.EFCore.Specifications;

public sealed class ModelBulkWrites(NonSharedFixture fixture) : NonSharedModelBulkUpdatesRelationalTestBase(fixture)
{
#if NET10_0
    protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
#else
    protected override ITestStoreFactory NonSharedTestStoreFactory => StoreFactory.Instance;
#endif
}

public sealed class TPHWrites(TPHWrites.Store fixture, ITestOutputHelper output)
    : TPHInheritanceBulkUpdatesTestBase<TPHWrites.Store>(fixture, output)
{
    public sealed class Store : TPHInheritanceBulkUpdatesFixture
    {
        // The unfiltered group delete removes an eagle and its prey in one
        // statement. ZoneTree checks the optional self-reference row by row.
        protected override void OnModelCreating(ModelBuilder builder, DbContext context)
        {
            base.OnModelCreating(builder, context);
            builder.Entity<Eagle>().HasMany(e => e.Prey).WithOne()
                .HasForeignKey(e => e.EagleId).OnDelete(DeleteBehavior.SetNull);
        }

        protected override string StoreName => nameof(TPHWrites);
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    }
}

public sealed class TPHFilteredWrites(TPHFilteredWrites.Store fixture, ITestOutputHelper output)
    : FiltersInheritanceBulkUpdatesRelationalTestBase<TPHFilteredWrites.Store>(fixture, output)
{
    protected override void ClearLog() => Fixture.TestSqlLoggerFactory.Clear();

    public sealed class Store : TPHInheritanceBulkUpdatesFixture
    {
        protected override string StoreName => nameof(TPHFilteredWrites);
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
        public override bool EnableFilters => true;
    }
}

public sealed class TPTWrites(TPTWrites.Store fixture, ITestOutputHelper output)
    : TPTInheritanceBulkUpdatesTestBase<TPTWrites.Store>(fixture, output)
{
    public sealed class Store : TPTInheritanceBulkUpdatesFixture
    {
        protected override string StoreName => nameof(TPTWrites);
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    }
}

public sealed class TPTFilteredWrites(TPTFilteredWrites.Store fixture, ITestOutputHelper output)
    : TPTFiltersInheritanceBulkUpdatesTestBase<TPTFilteredWrites.Store>(fixture, output)
{
    protected override void ClearLog() => Fixture.TestSqlLoggerFactory.Clear();

    public sealed class Store : TPTInheritanceBulkUpdatesFixture
    {
        protected override string StoreName => nameof(TPTFilteredWrites);
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
        public override bool EnableFilters => true;
    }
}

public sealed class TPCWrites(TPCWrites.Store fixture, ITestOutputHelper output)
    : TPCInheritanceBulkUpdatesTestBase<TPCWrites.Store>(fixture, output)
{
    public sealed class Store : TPCInheritanceBulkUpdatesFixture
    {
        protected override string StoreName => nameof(TPCWrites);
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
        public override bool UseGeneratedKeys => false;
    }
}

public sealed class TPCFilteredWrites(TPCFilteredWrites.Store fixture, ITestOutputHelper output)
    : TPCFiltersInheritanceBulkUpdatesTestBase<TPCFilteredWrites.Store>(fixture, output)
{
    protected override void ClearLog() => Fixture.TestSqlLoggerFactory.Clear();

    public sealed class Store : TPCInheritanceBulkUpdatesFixture
    {
        protected override string StoreName => nameof(TPCFilteredWrites);
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
        public override bool EnableFilters => true;
        public override bool UseGeneratedKeys => false;
    }
}
