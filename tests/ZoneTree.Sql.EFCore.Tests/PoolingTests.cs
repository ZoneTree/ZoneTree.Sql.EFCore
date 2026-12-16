using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using NUnit.Framework;

namespace ZoneTree.Sql.EFCore.Tests;

public partial class ProviderTests
{
    [Test]
    public async Task PooledContextsIsolateTrackingAndIdentityResolution()
    {
        _db.Add(new Product { Name = "stored", Lines = [new() { Quantity = 1 }, new() { Quantity = 2 }] });
        await _db.SaveChangesAsync();
        var pool = new PooledDbContextFactory<Shop>(_options, poolSize: 1);
        Guid instance;
        Product tracked;
        await using (var db = await pool.CreateDbContextAsync())
        {
            instance = db.ContextId.InstanceId;
            tracked = (await db.Products.FindAsync(1))!;
            tracked.Name = "local";
            Assert.That(db.Find<Product>(1), Is.SameAs(tracked));

            var products = db.Lines.OrderBy(l => l.Id).Select(l => l.Product);
            var tracking = await products.AsTracking().ToListAsync();
            Assert.That(tracking, Has.Count.EqualTo(2));
            Assert.That(tracking, Is.All.SameAs(tracked));
            var detached = await products.AsNoTracking().ToListAsync();
            Assert.That(detached[0], Is.Not.SameAs(detached[1]));
            Assert.That(detached[0].Name, Is.EqualTo("stored"));

            var resolved = products.AsNoTrackingWithIdentityResolution();
            var first = await resolved.ToListAsync();
            var second = resolved.ToList();
            Assert.That(first[0], Is.SameAs(first[1]).And.Not.SameAs(tracked));
            Assert.That(first[0].Name, Is.EqualTo("stored"));
            Assert.That(second[0], Is.SameAs(second[1]).And.Not.SameAs(first[0]));
            Assert.That(db.ChangeTracker.Entries().Single().Entity, Is.SameAs(tracked));

            // Return the context with a transaction and modified options.
            // Reset must roll the write back and discard the tracked instance.
            await db.Database.BeginTransactionAsync();
            await db.SaveChangesAsync();
            db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
            db.ChangeTracker.AutoDetectChangesEnabled = false;
            db.Database.SetCommandTimeout(7);
        }

        using var next = pool.CreateDbContext();
        Assert.That(next.ContextId.InstanceId, Is.EqualTo(instance));
        Assert.That(next.Database.CurrentTransaction, Is.Null);
        Assert.That(next.Database.GetDbConnection().State, Is.EqualTo(ConnectionState.Closed));
        Assert.That(next.Database.GetCommandTimeout(), Is.Null);
        Assert.That(next.ChangeTracker.QueryTrackingBehavior, Is.EqualTo(QueryTrackingBehavior.TrackAll));
        Assert.That(next.ChangeTracker.AutoDetectChangesEnabled, Is.True);
        Assert.That(next.ChangeTracker.Entries(), Is.Empty);
        var reloaded = (Product)next.Find(typeof(Product), 1)!;
        Assert.That(reloaded, Is.Not.SameAs(tracked));
        Assert.That(reloaded.Name, Is.EqualTo("stored"));
        Assert.That(await next.FindAsync<Product>(1), Is.SameAs(reloaded));
    }

    [Test]
    public async Task PooledReadersRecoverAfterCancellationEarlyExitAndProjectionFailure()
    {
        Seed();
        var pool = new PooledDbContextFactory<Shop>(_options, poolSize: 1);
        var stream = EF.CompileAsyncQuery((Shop db, int start) => db.Products
            .Where(p => p.Id >= start).OrderBy(p => p.Id).Select(p => p.Name));
        var lookup = EF.CompileQuery((Shop db, int id) => db.Products.Where(p => p.Id == id).Select(p => p.Name).Single());
        Guid? instance = null;
        for (var i = 0; i < 6; i++)
        {
            await using var db = await pool.CreateDbContextAsync();
            instance ??= db.ContextId.InstanceId;
            Assert.That(db.ContextId.InstanceId, Is.EqualTo(instance));
            var connection = db.Database.GetDbConnection();
            Assert.That(connection.State, Is.EqualTo(ConnectionState.Closed));
            await db.Database.OpenConnectionAsync();
            var id = 1 + i % 4;
            using var cancel = new CancellationTokenSource();
            await using (var rows = stream(db, id).GetAsyncEnumerator(cancel.Token))
            {
                Assert.That(await rows.MoveNextAsync(), Is.True);
                Assert.That(rows.Current, Is.EqualTo($"ab{id}"));
                if (i % 2 == 0)
                {
                    cancel.Cancel();
                    Assert.CatchAsync<OperationCanceledException>(async () => await rows.MoveNextAsync());
                }
            }

            Assert.That(lookup(db, 6), Is.EqualTo("ab6"));
            Assert.Throws<FormatException>(() => db.Products.OrderBy(p => p.Id)
                .Select(p => RejectSecondRow(p.Id)).ToList());
            Assert.That(lookup(db, id), Is.EqualTo($"ab{id}"));
            Assert.That(connection.State, Is.EqualTo(ConnectionState.Open));
            // The context reset closes the explicitly opened connection.
        }
    }

    private static int RejectSecondRow(int id)
        => id == 2 ? throw new FormatException("second row") : id;

    [Test]
    public async Task ConcurrentCompiledQueriesKeepNullableAndCollectionParametersIsolated()
    {
        Seed();
        var pool = new PooledDbContextFactory<Shop>(_options, poolSize: 3);
        var first = EF.CompileAsyncQuery((Shop db, int? group, int[] ids) => db.Products
            .Where(p => p.Group == group && ids.Contains(p.Id))
            .OrderBy(p => p.Id).Select(p => p.Id).FirstOrDefault());
        var range = EF.CompileQuery((Shop db, int? group, int minimum) => db.Products
            .Where(p => p.Group == group && p.Id >= minimum).OrderBy(p => p.Id).Select(p => p.Id));
        int[][] selections = [[], [6], [1, 3, 5], [6, 3], [4, 1, 2, 5]];
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task Read(int worker)
        {
            await start.Task;
            for (int i = 0; i < 15; i++)
            {
                await using var db = await pool.CreateDbContextAsync();
                int? group = (worker + i) % 2 == 0 ? 2 : null;
                var ids = selections[(worker + i) % selections.Length];
                var minimum = 1 + (worker * 3 + i) % 7;
                var matching = Enumerable.Range(1, 6).Where(id => (id % 2 == 0) == group.HasValue);
                Assert.That(await first(db, group, ids), Is.EqualTo(matching.FirstOrDefault(ids.Contains)));
                Assert.That(range(db, group, minimum).ToArray(), Is.EqualTo(matching.Where(id => id >= minimum)));
                Assert.That(db.ChangeTracker.Entries(), Is.Empty);
            }
        }

        var readers = Enumerable.Range(0, 8).Select(Read).ToArray();
        start.SetResult();
        await Task.WhenAll(readers).WaitAsync(TimeSpan.FromSeconds(45));
    }
}
