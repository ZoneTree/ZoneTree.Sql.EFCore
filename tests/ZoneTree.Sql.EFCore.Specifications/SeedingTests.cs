using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Xunit;

namespace ZoneTree.Sql.EFCore.Specifications.Integrity;

public sealed class Seeding : SeedingTestBase, IAsyncLifetime
{
#if NET11_0_OR_GREATER
    private static CancellationToken Token => TestContext.Current.CancellationToken;
#else
    private static CancellationToken Token => CancellationToken.None;
#endif

    protected override TestStore TestStore { get; } = StoreFactory.Instance.Create(nameof(Seeding));

    protected override SeedingContext CreateContextWithEmptyDatabase(string testId)
        => new SeedContext(testId, TestStore);

    private sealed class SeedContext(string id, TestStore store, Action<DbContextOptionsBuilder>? configure = null)
        : SeedingContext(id)
    {
        protected override void OnConfiguring(DbContextOptionsBuilder builder)
        {
            store.AddProviderOptions(builder);
            configure?.Invoke(builder);
        }
    }

    private sealed class SeedFailure : Exception;

    [Theory, InlineData(false), InlineData(true)]
    public async Task Failed_seed_rolls_back_its_writes_and_retries_on_the_existing_schema(bool async)
    {
        var created = new List<bool>();
        void Configure(DbContextOptionsBuilder options)
        {
            options.UseSeeding((context, schemaCreated) =>
            {
                Assert.False(async);
                Assert.NotNull(context.Database.CurrentTransaction);
                created.Add(schemaCreated);
                if (context.Set<Seed>().Any(s => s.Id == 323)) return;
                context.Add(new Seed { Id = 323, Species = "Pear" });
                context.SaveChanges();
                if (schemaCreated) throw new SeedFailure();
            });
            options.UseAsyncSeeding(async (context, schemaCreated, token) =>
            {
                Assert.True(async);
                Assert.NotNull(context.Database.CurrentTransaction);
                created.Add(schemaCreated);
                if (await context.Set<Seed>().AnyAsync(s => s.Id == 323, token)) return;
                context.Add(new Seed { Id = 323, Species = "Pear" });
                await context.SaveChangesAsync(token);
                if (schemaCreated) throw new SeedFailure();
            });
        }

        Task<bool> EnsureCreated(DbContext context)
            => async ? context.Database.EnsureCreatedAsync(Token) : Task.FromResult(context.Database.EnsureCreated());

        await using (var failed = new SeedContext("failure", TestStore, Configure))
        {
            await Assert.ThrowsAsync<SeedFailure>(() => EnsureCreated(failed));
            Assert.Null(failed.Database.CurrentTransaction);
            Assert.Equal(2, await failed.Set<Seed>().CountAsync(Token));
        }

        await using var retry = new SeedContext("retry", TestStore, Configure);
        Assert.Empty(retry.ChangeTracker.Entries());
        Assert.False(await EnsureCreated(retry));
        Assert.False(await EnsureCreated(retry));
        Assert.Null(retry.Database.CurrentTransaction);
        Assert.Equal(new[] { true, false, false }, created);
        Assert.Equal(new[] { "Apple", "Orange", "Pear" },
            await retry.Set<Seed>().OrderBy(s => s.Id).Select(s => s.Species).ToListAsync(Token));
    }

    [Fact]
    public async Task Cancellation_after_saving_seed_data_rolls_back_before_the_next_context()
    {
        using var cancellation = new CancellationTokenSource();
        await using (var failed = new SeedContext("cancel", TestStore, options =>
            options.UseAsyncSeeding(async (context, _, token) =>
            {
                context.Add(new Seed { Id = 323, Species = "Pear" });
                await context.SaveChangesAsync(token);
                cancellation.Cancel();
                token.ThrowIfCancellationRequested();
            })))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => failed.Database.EnsureCreatedAsync(cancellation.Token));
            Assert.Null(failed.Database.CurrentTransaction);
        }

        await using var retry = CreateContextWithEmptyDatabase("recovery");
        Assert.False(await retry.Database.EnsureCreatedAsync(Token));
        Assert.Empty(retry.ChangeTracker.Entries());
        Assert.Equal(2, await retry.Set<Seed>().CountAsync(Token));
        retry.Add(new Seed { Id = 323, Species = "Pear" });
        Assert.Equal(1, await retry.SaveChangesAsync(Token));
    }

#if NET10_0
    public Task InitializeAsync() => ((RelationalTestStore)TestStore).OpenConnectionAsync();
    public async Task DisposeAsync() => await TestStore.DisposeAsync();
#else
    public ValueTask InitializeAsync() => new(((RelationalTestStore)TestStore).OpenConnectionAsync());
    public ValueTask DisposeAsync() => TestStore.DisposeAsync();
#endif
}
