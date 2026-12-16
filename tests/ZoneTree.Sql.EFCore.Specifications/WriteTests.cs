using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.TestModels.ConcurrencyModel;
using Microsoft.EntityFrameworkCore.TestModels.UpdatesModel;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Microsoft.EntityFrameworkCore.Update;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ZoneTree.Sql.EFCore.Specifications;

public sealed class Transactions(Transactions.Store fixture) : TransactionTestBase<Transactions.Store>(fixture)
{
    protected override bool SnapshotSupported => true;
    protected override bool DirtyReadsOccur => false;

    protected override DbContext CreateContextWithConnectionString()
    {
        var builder = new DbContextOptionsBuilder();
        if (!StoreFactory.Server)
            builder.UseZoneTreeSql(new ZoneTreeSqlConnection(TestStore.ConnectionString), StoreFactory.Configure, contextOwnsConnection: true);
        else
            builder.UseZoneTreeSqlServer(TestStore.ConnectionString, StoreFactory.Configure);
        return new DbContext(Fixture.AddOptions(builder).UseInternalServiceProvider(Fixture.ServiceProvider).Options);
    }

    public sealed class Store : TransactionFixtureBase
    {
        protected override string StoreName => nameof(Transactions);
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;

        public override DbContextOptionsBuilder AddOptions(DbContextOptionsBuilder builder)
        {
            // EF tests partial success with ambient transactions disabled. Each
            // insert must be a separate statement for that scenario.
            new ZoneTreeSqlDbContextOptionsBuilder(builder).MaxBatchSize(1);
            return base.AddOptions(builder).ConfigureWarnings(w => w.Log(RelationalEventId.AmbientTransactionWarning));
        }

        public override async Task ReseedAsync()
        {
            await using var context = CreateContext();
            await context.Set<TransactionOrder>().ExecuteDeleteAsync();
            await context.Set<TransactionCustomer>().ExecuteDeleteAsync();
            await SeedAsync(context);
        }
    }
}

public sealed class OptimisticConcurrency(OptimisticConcurrency.Store fixture)
    : OptimisticConcurrencyRelationalTestBase<OptimisticConcurrency.Store, byte[]>(fixture)
{
    protected override void UseTransaction(DatabaseFacade facade, IDbContextTransaction transaction)
        => facade.UseTransaction(transaction.GetDbTransaction());

    public sealed class Store : F1RelationalFixture<byte[]>
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
        public override TestHelpers TestHelpers { get; } = new ZoneTreeTestHelpers();

        protected override void BuildModelExternal(ModelBuilder builder)
        {
            base.BuildModelExternal(builder);
            // ZoneTree has no auto-incrementing rowversion type. Compare the
            // original mapped values on update and delete.
            foreach (var type in new[] { typeof(Team), typeof(Chassis), typeof(Driver) })
                foreach (var property in builder.Entity(type).Metadata.GetDeclaredProperties())
                    if (!property.IsKey() && property.Name != "Version")
                        property.IsConcurrencyToken = true;
        }
    }
}

internal sealed class ZoneTreeTestHelpers : RelationalTestHelpers
{
    public override IServiceCollection AddProviderServices(IServiceCollection services)
        => services.AddEntityFrameworkZoneTreeSql();

    public override DbContextOptionsBuilder UseProviderOptions(DbContextOptionsBuilder builder)
        => builder.UseZoneTreeSql("Data Source=:memory:", StoreFactory.Configure);
}

public sealed class GeneratedFixup(GeneratedFixup.Store fixture)
    : StoreGeneratedFixupRelationalTestBase<GeneratedFixup.Store>(fixture)
{
    protected override bool EnforcesFKs => true;

    protected override void UseTransaction(DatabaseFacade facade, IDbContextTransaction transaction)
        => facade.UseTransaction(transaction.GetDbTransaction());

    public sealed class Store : StoreGeneratedFixupRelationalFixtureBase
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    }
}

public sealed class GeneratedValues(GeneratedValues.Store fixture)
    : StoreValueGenerationTestBase<GeneratedValues.Store>(fixture)
{
    public sealed class Store : StoreValueGenerationFixtureBase
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    }
}

public sealed class Updates(Updates.Store fixture) : UpdatesRelationalTestBase<Updates.Store>(fixture)
{
    public override void Identifiers_are_generated_correctly()
    {
        using var context = CreateContext();
        var type = context.Model.FindEntityType(typeof(
            LoginEntityTypeWithAnExtremelyLongAndOverlyConvolutedNameThatIsUsedToVerifyThatTheStoreIdentifierGenerationLengthLimitIsWorkingCorrectly))!;
        var name = type.ClrType.Name;
        Assert.Equal(name, type.GetTableName());
        Assert.Equal($"PK_{name}", type.GetKeys().Single().GetName());
        var fk = type.GetForeignKeys().Single();
        Assert.Equal($"FK_{name}_Profile_{string.Join("_", fk.Properties.Select(p => p.Name))}", fk.GetConstraintName());
        var index = type.GetIndexes().Single();
        Assert.Equal($"IX_{name}_{string.Join("_", index.Properties.Select(p => p.Name))}", index.GetDatabaseName());
    }

    public sealed class Store : UpdatesRelationalFixture
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;

        protected override void OnModelCreating(ModelBuilder builder, DbContext context)
        {
            base.OnModelCreating(builder, context);
            // The shared ProductCategory.ProductId needs one principal table
            // for both product subtypes.
            builder.Entity<ProductBase>();
        }
    }
}

public sealed class ModelUpdates(NonSharedFixture fixture) : NonSharedModelUpdatesTestBase(fixture)
{
    public override async Task DbUpdateException_Entries_is_correct_with_multiple_inserts(bool async)
    {
        // A single multi-row INSERT fails atomically. No individual row
        // position is returned, so the exception must include the whole batch.
#if NET10_0
        var factory = await InitializeAsync<DbContext>(
#else
        var factory = await InitializeNonSharedTest<DbContext>(
#endif
            onModelCreating: b => b.Entity<Blog>().HasIndex(x => x.Name).IsUnique());
#if NET10_0
        await using var context = factory.CreateContext();
#else
        await using var context = factory.CreateDbContext();
#endif
        context.Add(new Blog { Name = "duplicate" });
        await context.SaveChangesAsync();
        Blog[] rows = [new() { Name = "first" }, new() { Name = "duplicate" }, new() { Name = "last" }];
        context.AddRange(rows);
        var failure = async
            ? await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync())
            : Assert.Throws<DbUpdateException>(() => context.SaveChanges());
        Assert.Equal(rows, failure.Entries.Select(e => e.Entity));
        Assert.Equal("duplicate", (await context.Set<Blog>().AsNoTracking().SingleAsync()).Name);
    }

#if NET10_0
    protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
#else
    protected override ITestStoreFactory NonSharedTestStoreFactory => StoreFactory.Instance;
#endif
}
