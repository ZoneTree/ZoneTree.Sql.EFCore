using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.TestModels.TransportationModel;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Xunit;
#if NET11_0_OR_GREATER
using Microsoft.EntityFrameworkCore.Query.Inheritance;
#else
using Xunit.Abstractions;
#endif

namespace ZoneTree.Sql.EFCore.Specifications;

public sealed class TableSplitting(NonSharedFixture fixture, ITestOutputHelper output)
    : TableSplittingTestBase(fixture, output)
{
    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.Entity<Engine>().ToTable("Vehicles").Property(e => e.Computed).HasComputedColumnSql("1");
    }

#if NET10_0
    protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
#else
    protected override ITestStoreFactory NonSharedTestStoreFactory => StoreFactory.Instance;
#endif
}

public sealed class EntitySplitting(NonSharedFixture fixture, ITestOutputHelper output)
    : EntitySplittingTestBase(fixture, output)
{
#if NET10_0
    protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
#else
    protected override ITestStoreFactory NonSharedTestStoreFactory => StoreFactory.Instance;
#endif
}

public sealed class TPTTableSplitting(NonSharedFixture fixture, ITestOutputHelper output)
    : TPTTableSplittingTestBase(fixture, output)
{
    // A dependent cannot update a shared row without its TPT parent.
    public override Task Can_insert_dependent_with_just_one_parent()
        => Assert.ThrowsAsync<DbUpdateConcurrencyException>(base.Can_insert_dependent_with_just_one_parent);

#if NET10_0
    protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
#else
    protected override ITestStoreFactory NonSharedTestStoreFactory => StoreFactory.Instance;
#endif
}

public sealed class TPTInheritance(TPTInheritance.Store fixture, ITestOutputHelper output)
    : TPTInheritanceQueryTestBase<TPTInheritance.Store>(fixture, output)
{
    protected override void UseTransaction(DatabaseFacade facade, IDbContextTransaction transaction)
        => facade.UseTransaction(transaction.GetDbTransaction());

    public sealed class Store : TPTInheritanceQueryFixture
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    }
}

public sealed class TPCInheritance(TPCInheritance.Store fixture, ITestOutputHelper output)
    : TPCInheritanceQueryTestBase<TPCInheritance.Store>(fixture, output)
{
    protected override void UseTransaction(DatabaseFacade facade, IDbContextTransaction transaction)
        => facade.UseTransaction(transaction.GetDbTransaction());

    public sealed class Store : TPCInheritanceQueryFixture
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
        public override bool UseGeneratedKeys => false;
    }
}
