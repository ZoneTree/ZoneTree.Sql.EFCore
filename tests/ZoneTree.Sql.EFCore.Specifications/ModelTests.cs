using Microsoft.EntityFrameworkCore.TestModels.ManyToManyModel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Query;
#if NET11_0_OR_GREATER
using Microsoft.EntityFrameworkCore.Query.Inheritance;
#endif
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.TestUtilities;
#if NET11_0_OR_GREATER
using Xunit;
#else
using Xunit.Abstractions;
#endif

namespace ZoneTree.Sql.EFCore.Specifications;

public sealed class PropertyValues(PropertyValues.Store fixture) : PropertyValuesRelationalTestBase<PropertyValues.Store>(fixture)
{
    public sealed class Store : PropertyValuesRelationalFixture
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    }
}

public sealed class ComplexTracking(ComplexTracking.Store fixture, ITestOutputHelper output)
    : ComplexTypesTrackingRelationalTestBase<ComplexTracking.Store>(fixture, output)
{
    public sealed class Store : RelationalFixtureBase, ITestSqlLoggerFactory
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    }
}

public sealed class Inheritance(Inheritance.Store fixture, ITestOutputHelper output)
    : TPHInheritanceQueryTestBase<Inheritance.Store>(fixture, output)
{
    protected override void UseTransaction(DatabaseFacade facade, IDbContextTransaction transaction)
        => facade.UseTransaction(transaction.GetDbTransaction());

    public sealed class Store : TPHInheritanceQueryFixture
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    }
}

public sealed class InheritedRelationships(InheritedRelationships.Store fixture)
    : InheritanceRelationshipsQueryRelationalTestBase<InheritedRelationships.Store>(fixture)
{
    public sealed class Store : InheritanceRelationshipsQueryRelationalFixture
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    }
}

public sealed class ManyToManyUpdates(ManyToManyUpdates.Store fixture)
    : ManyToManyTrackingRelationalTestBase<ManyToManyUpdates.Store>(fixture)
{
    public sealed class Store : ManyToManyTrackingRelationalFixture, ITestSqlLoggerFactory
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
