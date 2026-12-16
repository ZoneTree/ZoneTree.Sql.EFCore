using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.TestModels.ManyToManyModel;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Fields = Microsoft.EntityFrameworkCore.TestModels.ManyToManyFieldsModel;

namespace ZoneTree.Sql.EFCore.Specifications;

public sealed class ExplicitLoading(ExplicitLoading.Store fixture) : LoadTestBase<ExplicitLoading.Store>(fixture)
{
    public sealed class Store : LoadFixtureBase
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    }
}

public sealed class FieldLoading(FieldLoading.Store fixture) : FieldsOnlyLoadTestBase<FieldLoading.Store>(fixture)
{
    public sealed class Store : FieldsOnlyLoadFixtureBase
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    }
}

public sealed class ProxyLoading(ProxyLoading.Store fixture) : LazyLoadProxyRelationalTestBase<ProxyLoading.Store>(fixture)
{
    [Theory, InlineData(false), InlineData(true)]
    public void FailedLoadCanBeRetried(bool manyToMany)
    {
        using var context = Fixture.CreateContext();
        var parent = context.Set<Parent>().Single();
        var entry = manyToMany
            ? context.Entry(parent).Collection(e => e.ManyChildren!)
            : context.Entry(parent).Collection(e => e.Children!);
        Assert.False(entry.IsLoaded);

        // Produce an actual query failure without installing an interceptor
        // that would force all proxy reads through the command pipeline.
        using (var transaction = context.Database.BeginTransaction())
        {
            context.Database.ExecuteSqlRaw("ALTER TABLE Child RENAME TO Unavailable");
            Assert.Throws<ZoneTreeSqlException>(() => manyToMany ? parent.ManyChildren : parent.Children);
            Assert.False(entry.IsLoaded);
            transaction.Rollback();
        }

        Assert.NotEmpty((manyToMany ? parent.ManyChildren : parent.Children)!);
        Assert.True(entry.IsLoaded);
    }

    // ZoneTree preserves the scale of the seeded 1.0m charge.
    protected override string SerializedBlogs1 => base.SerializedBlogs1.Replace("\"Charge\": 1.00", "\"Charge\": 1.0");
    protected override string SerializedBlogs2 => base.SerializedBlogs2.Replace("\"Charge\": 1.00", "\"Charge\": 1.0");

    public sealed class Store : LoadRelationalFixtureBase
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
        public override DbContextOptionsBuilder AddOptions(DbContextOptionsBuilder builder)
            => base.AddOptions(builder).UseLazyLoadingProxies();
    }
}

public abstract class ManyLoadingSuite<TStore>(TStore fixture) : ManyToManyLoadTestBase<TStore>(fixture)
    where TStore : ManyLoadingSuite<TStore>.ManyStore, new()
{
    public abstract class ManyStore : ManyToManyLoadFixtureBase, ITestSqlLoggerFactory
    {
        public TestSqlLoggerFactory TestSqlLoggerFactory => (TestSqlLoggerFactory)ListLoggerFactory;
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;

        protected override void OnModelCreating(ModelBuilder builder, DbContext context)
        {
            base.OnModelCreating(builder, context);
            builder.Entity<JoinOneSelfPayload>().Property(x => x.Payload).HasDefaultValueSql("CURRENT_TIMESTAMP");
            builder.Entity<UnidirectionalJoinOneSelfPayload>().Property(x => x.Payload).HasDefaultValueSql("CURRENT_TIMESTAMP");
            builder.Entity<JoinOneToThreePayloadFull>().Property(x => x.Payload).HasDefaultValue("Generated");
            builder.Entity<UnidirectionalJoinOneToThreePayloadFull>().Property(x => x.Payload).HasDefaultValue("Generated");
            foreach (var name in new[] { "JoinOneToThreePayloadFullShared", "UnidirectionalJoinOneToThreePayloadFullShared" })
                builder.SharedTypeEntity<Dictionary<string, object>>(name).IndexerProperty<string>("Payload")
                    .HasDefaultValue("Generated");
        }
    }
}

public sealed class ManyLoading(ManyLoading.Store fixture) : ManyLoadingSuite<ManyLoading.Store>(fixture)
{
    public sealed class Store : ManyStore;
}

public sealed class ManyProxyLoading(ManyProxyLoading.Store fixture) : ManyLoadingSuite<ManyProxyLoading.Store>(fixture)
{
    protected override bool ExpectLazyLoading => true;

    public sealed class Store : ManyStore
    {
        protected override string StoreName => nameof(ManyProxyLoading);
        public override DbContextOptionsBuilder AddOptions(DbContextOptionsBuilder builder)
            => base.AddOptions(builder).UseLazyLoadingProxies();

        protected override IServiceCollection AddServices(IServiceCollection services)
            => base.AddServices(services.AddEntityFrameworkProxies());
    }
}

public sealed class ManyFieldLoading(ManyFieldLoading.Store fixture) : ManyToManyFieldsLoadTestBase<ManyFieldLoading.Store>(fixture)
{
    public sealed class Store : ManyToManyFieldsLoadFixtureBase, ITestSqlLoggerFactory
    {
        public TestSqlLoggerFactory TestSqlLoggerFactory => (TestSqlLoggerFactory)ListLoggerFactory;
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;

        protected override void OnModelCreating(ModelBuilder builder, DbContext context)
        {
            base.OnModelCreating(builder, context);
            builder.Entity<Fields.JoinOneSelfPayload>().Property(e => e.Payload).HasDefaultValueSql("CURRENT_TIMESTAMP");
            builder.Entity<Fields.JoinOneToThreePayloadFull>().Property(e => e.Payload).HasDefaultValue("Generated");
            builder.SharedTypeEntity<Dictionary<string, object>>("JoinOneToThreePayloadFullShared")
                .IndexerProperty<string>("Payload").HasDefaultValue("Generated");
        }
    }
}
