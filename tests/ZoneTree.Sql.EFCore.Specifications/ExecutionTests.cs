using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.TestUtilities;

namespace ZoneTree.Sql.EFCore.Specifications;

public sealed class ConcurrencyChecks(ConcurrencyChecks.Store store)
    : ConcurrencyDetectorEnabledRelationalTestBase<ConcurrencyChecks.Store>(store)
{
    public sealed class Store : ConcurrencyDetectorFixtureBase, ITestSqlLoggerFactory
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
        public TestSqlLoggerFactory TestSqlLoggerFactory => (TestSqlLoggerFactory)ListLoggerFactory;
    }
}

public sealed class DisabledChecks(DisabledChecks.Store store)
    : ConcurrencyDetectorDisabledRelationalTestBase<DisabledChecks.Store>(store)
{
    public sealed class Store : ConcurrencyDetectorFixtureBase, ITestSqlLoggerFactory
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
        public TestSqlLoggerFactory TestSqlLoggerFactory => (TestSqlLoggerFactory)ListLoggerFactory;
        protected override string StoreName => "ConcurrencyDetectorDisabled";
        public override DbContextOptionsBuilder AddOptions(DbContextOptionsBuilder builder)
            => base.AddOptions(builder).EnableThreadSafetyChecks(false);
    }
}

public sealed class IncludeOneToOne(IncludeOneToOne.Store store) : IncludeOneToOneTestBase<IncludeOneToOne.Store>(store)
{
    public sealed class Store : OneToOneQueryFixtureBase, ITestSqlLoggerFactory
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
        public TestSqlLoggerFactory TestSqlLoggerFactory => (TestSqlLoggerFactory)ListLoggerFactory;
    }
}

public sealed class Constructors(Constructors.Store store) : WithConstructorsTestBase<Constructors.Store>(store)
{
    protected override void UseTransaction(DatabaseFacade facade, IDbContextTransaction transaction)
        => facade.UseTransaction(transaction.GetDbTransaction());

    public sealed class Store : WithConstructorsFixtureBase
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
        protected override void OnModelCreating(ModelBuilder builder, DbContext context)
        {
            base.OnModelCreating(builder, context);
            builder.Entity<BlogQuery>().HasNoKey().ToSqlQuery("SELECT * FROM Blog");
        }
    }
}
