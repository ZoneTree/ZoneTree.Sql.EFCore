using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.TestUtilities;

namespace ZoneTree.Sql.EFCore.Specifications;

public sealed class GraphUpdates(GraphUpdates.Store fixture) : GraphSuite<GraphUpdates.Store>(fixture)
{
    public sealed class Store : GraphStore
    {
        protected override string StoreName => nameof(GraphUpdates);
        public override bool AutoDetectChanges => true;
    }
}

public sealed class NotificationGraphUpdates(NotificationGraphUpdates.Store fixture) : GraphSuite<NotificationGraphUpdates.Store>(fixture)
{
    // The base tests replace navigations with List<T>. Mutate the existing
    // ObservableHashSet instead so each removal reaches EF without a scan.
    public override Task Clearing_shadow_key_owned_collection_throws(bool async, bool useUpdate, bool addNew)
        => ExecuteWithStrategyInTransactionAsync(async context =>
        {
            var owner = new Owner { Owned = new Owned(), OwnedCollection = { new Owned(), new Owned() } };
            await SaveAndReattach(context, owner, async, useUpdate);
            owner.OwnedCollection.Clear();
            if (addNew)
            {
                owner.OwnedCollection.Add(new Owned());
                owner.OwnedCollection.Add(new Owned());
            }

            var error = async
                ? await Assert.ThrowsAsync<InvalidOperationException>(() => context.SaveChangesAsync())
                : Assert.Throws<InvalidOperationException>(() => context.SaveChanges());
            Assert.Equal(CoreStrings.UnknownShadowKeyValue("Owner.OwnedCollection#Owned", "Id"), error.Message);
        });

    public override Task Clearing_CLR_key_owned_collection(bool async, bool useUpdate, bool addNew)
        => ExecuteWithStrategyInTransactionAsync(async context =>
        {
            var owner = new OwnerWithKeyedCollection
            {
                Owned = new Owned(), OwnedWithKey = new OwnedWithKey(),
                OwnedCollection = { new OwnedWithKey(), new OwnedWithKey() }
            };
            await SaveAndReattach(context, owner, async, useUpdate);
            owner.OwnedCollection.Clear();
            owner.OwnedCollectionPrivateKey.Clear();
            if (addNew)
            {
                owner.OwnedCollection.Add(new OwnedWithKey { Bar = "first" });
                owner.OwnedCollection.Add(new OwnedWithKey { Bar = "second" });
                owner.OwnedCollectionPrivateKey.Add(new OwnedWithPrivateKey { Bar = "private1" });
                owner.OwnedCollectionPrivateKey.Add(new OwnedWithPrivateKey { Bar = "private2" });
            }
            if (async) await context.SaveChangesAsync();
            else context.SaveChanges();
        }, async context =>
        {
            var rows = context.Set<OwnerWithKeyedCollection>();
            var owner = async ? await rows.SingleAsync() : rows.Single();
            Assert.Equal(addNew ? new[] { "first", "second" } : [],
                owner.OwnedCollection.Select(x => x.Bar).OrderBy(x => x));
            Assert.Equal(addNew ? new[] { "private1", "private2" } : [],
                owner.OwnedCollectionPrivateKey.Select(x => x.Bar).OrderBy(x => x));
        });

    private static async Task SaveAndReattach(DbContext context, object owner, bool async, bool update)
    {
        if (async)
        {
            await context.AddAsync(owner);
            await context.SaveChangesAsync();
        }
        else
        {
            context.Add(owner);
            context.SaveChanges();
        }
        context.ChangeTracker.Clear();
        if (update) context.Update(owner);
        else context.Attach(owner);
    }

    public sealed class Store : GraphStore
    {
        protected override string StoreName => nameof(NotificationGraphUpdates);
        public override bool AutoDetectChanges => false;

        protected override void OnModelCreating(ModelBuilder builder, DbContext context)
        {
            builder.HasChangeTrackingStrategy(ChangeTrackingStrategy.ChangingAndChangedNotificationsWithOriginalValues);
            base.OnModelCreating(builder, context);
        }
    }
}

public abstract class GraphSuite<TStore>(TStore fixture) : GraphUpdatesTestBase<TStore>(fixture)
    where TStore : GraphSuite<TStore>.GraphStore, new()
{
    protected override IQueryable<Root> ModifyQueryRoot(IQueryable<Root> query) => query.AsSplitQuery();
    protected override void UseTransaction(DatabaseFacade facade, IDbContextTransaction transaction)
        => facade.UseTransaction(transaction.GetDbTransaction());

    public abstract class GraphStore : GraphUpdatesFixtureBase
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;

        public override PoolableDbContext CreateContext()
        {
            var context = base.CreateContext();
            context.ChangeTracker.AutoDetectChangesEnabled = AutoDetectChanges;
            return context;
        }

        protected override void OnModelCreating(ModelBuilder builder, DbContext context)
        {
            base.OnModelCreating(builder, context);

            // An auto-generated INTEGER key must be the sole primary key.
            builder.Entity<Owner>().OwnsMany(e => e.OwnedCollection).HasKey("Id");
            builder.Entity<OwnerWithKeyedCollection>().OwnsMany(e => e.OwnedCollection).HasKey(e => e.OwnedWithKeyId);
            builder.Entity<OwnerWithKeyedCollection>().OwnsMany(e => e.OwnedCollectionPrivateKey).HasKey("PrivateKey");
            var root = builder.Entity<OwnerRoot>();
            var optional = root.OwnsMany(e => e.OptionalChildren);
            optional.HasKey("Id");
            optional.OwnsMany(e => e.Children).HasKey("Id");
            var required = root.OwnsMany(e => e.RequiredChildren);
            required.HasKey("Id");
            required.OwnsMany(e => e.Children).HasKey("Id");

            builder.Entity<AccessState>().Property(e => e.AccessStateId).ValueGeneratedNever();
            builder.Entity<AccessState>().HasData(new AccessState { AccessStateId = 1 });
            builder.Entity<Cruiser>().Property(e => e.IdUserState).HasDefaultValue(1);
            builder.Entity<Cruiser>().HasOne(e => e.UserState).WithMany(e => e.Users).HasForeignKey(e => e.IdUserState);
            builder.Entity<AccessStateWithSentinel>().Property(e => e.AccessStateWithSentinelId).ValueGeneratedNever();
            builder.Entity<AccessStateWithSentinel>().HasData(new AccessStateWithSentinel { AccessStateWithSentinelId = 1 });
            builder.Entity<CruiserWithSentinel>().Property(e => e.IdUserState).HasDefaultValue(1).HasSentinel(667);
            builder.Entity<CruiserWithSentinel>().HasOne(e => e.UserState).WithMany(e => e.Users).HasForeignKey(e => e.IdUserState);
            builder.Entity<SomethingOfCategoryA>().Property<int>("CategoryId").HasDefaultValue(1);
            builder.Entity<SomethingOfCategoryB>().Property(e => e.CategoryId).HasDefaultValue(2);
            builder.Entity<CompositeKeyWith<int>>().Property(e => e.PrimaryGroup).HasDefaultValue(1).HasSentinel(1);
            builder.Entity<CompositeKeyWith<bool>>().Property(e => e.PrimaryGroup).HasDefaultValue(true);
            builder.Entity<CompositeKeyWith<bool?>>().Property(e => e.PrimaryGroup).HasDefaultValue(true);
        }
    }
}
