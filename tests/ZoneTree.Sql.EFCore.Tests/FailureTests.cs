using System.Diagnostics;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using NUnit.Framework;
using ZoneTree.Sql.Client;
using ZoneTree.Sql.Server;

namespace ZoneTree.Sql.EFCore.Tests;

public partial class ProviderTests
{
    [TestCase(true)]
    [TestCase(false)]
    public async Task MixedWritesRollBackAtAnEmptyReturningResult(bool useAsync)
    {
        var items = Enumerable.Range(1, 4).Select(i => new Product { Name = $"original-{i}" }).ToArray();
        _db.AddRange(items);
        _db.SaveChanges();
        await _db.Products.Where(x => x.Id == 2).ExecuteUpdateAsync(b => b.SetProperty(p => p.Revision, 9));
        foreach (var item in items) item.Price = item.Id;
        var error = useAsync
            ? Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => _db.SaveChangesAsync())
            : Assert.Throws<DbUpdateConcurrencyException>(() => _db.SaveChanges());
        Assert.That(error!.Entries.Single().Entity, Is.SameAs(items[1]));
        _db.ChangeTracker.Clear();
        Assert.That(await _db.Products.CountAsync(x => x.Price != 0), Is.Zero);
        foreach (var item in _db.Products) item.Price = item.Id;
        _db.AddRange(new Product { Id = 51, Name = "manual" }, new Product { Name = "generated" });
        Assert.That(useAsync ? await _db.SaveChangesAsync() : _db.SaveChanges(), Is.EqualTo(6));
        Assert.That(await _db.Products.CountAsync(x => x.Price != 0), Is.EqualTo(4));
        Assert.That(_db.Products.Count(), Is.EqualTo(6));
    }

    private sealed class ClientFirst { public int Id { get; set; } }
    private sealed class Generated { public int Id { get; set; } public int? Data { get; set; } }
    private sealed class ClientLast { public int Id { get; set; } }

    private sealed class MixedContext(DbContextOptions<MixedContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder builder)
        {
            builder.Entity<ClientFirst>().ToTable("A;first").Property(x => x.Id).ValueGeneratedNever();
            builder.Entity<Generated>().ToTable("B;middle").Property(x => x.Data).IsConcurrencyToken();
            builder.Entity<ClientLast>().ToTable("C;last").Property(x => x.Id).ValueGeneratedNever();
        }
    }

    private MixedContext CreateMixedContext()
    {
        var builder = new DbContextOptionsBuilder<MixedContext>();
        if (server) builder.UseZoneTreeSqlServer(_connection, b => b.UseNativeQueries(native));
        else builder.UseZoneTreeSql(_connection, b => b.UseNativeQueries(native));
        return new MixedContext(builder.Options);
    }

    [TestCase(true), TestCase(false)]
    public async Task NullConcurrencyTokensUseIsNullInSingleAndBatchedWrites(bool useAsync)
    {
        await using var db = CreateMixedContext();
        db.Database.ExecuteSqlRaw(db.Database.GenerateCreateScript());
        var first = new Generated();
        var second = new Generated();
        db.AddRange(first, second);
        await db.SaveChangesAsync();

        first.Data = 10;
        Assert.That(useAsync ? await db.SaveChangesAsync() : db.SaveChanges(), Is.EqualTo(1));
        first.Data = null;
        db.Remove(second);
        Assert.That(useAsync ? await db.SaveChangesAsync() : db.SaveChanges(), Is.EqualTo(2));
        Assert.That(db.Set<Generated>().AsNoTracking().Single().Data, Is.Null);

        // A concurrent writer makes the original IS NULL predicate false.
        await db.Set<Generated>().ExecuteUpdateAsync(s => s.SetProperty(x => x.Data, 20));
        db.Remove(first);
        if (useAsync) Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync());
        else Assert.Throws<DbUpdateConcurrencyException>(() => db.SaveChanges());
        Assert.That(db.Set<Generated>().AsNoTracking().Single().Data, Is.EqualTo(20));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task NativeBatchExecutesLeadingAndTrailingNonQueries(bool useAsync)
    {
        await using var db = CreateMixedContext();
        db.Database.ExecuteSqlRaw(db.Database.GenerateCreateScript());
        var first = new Generated { Data = 10 };
        var second = new Generated { Data = 20 };
        db.AddRange(new ClientFirst { Id = 15 }, first, second, new ClientLast { Id = 25 });
        Assert.That(useAsync ? await db.SaveChangesAsync() : db.SaveChanges(), Is.EqualTo(4));
        Assert.That(first.Id, Is.GreaterThan(0));
        Assert.That(second.Id, Is.GreaterThan(first.Id));
        db.ChangeTracker.Clear();
        Assert.That(db.Set<ClientFirst>().Single().Id, Is.EqualTo(15));
        Assert.That(db.Set<ClientLast>().Single().Id, Is.EqualTo(25));
        Assert.That(db.Set<Generated>().Single(x => x.Id == second.Id).Data, Is.EqualTo(20));

        db.ChangeTracker.Clear();
        db.AddRange(new ClientFirst { Id = 16 }, new ClientLast { Id = 25 });
        if (useAsync) Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        else Assert.Throws<DbUpdateException>(() => db.SaveChanges());
        Assert.That(db.Set<ClientFirst>().Count(), Is.EqualTo(1));
    }

    [Test]
    public async Task ConcurrentMigratorsApplyExactlyOneCopy()
    {
        await using var first = RebuildDatabase();
        first.Database.ExecuteSqlRaw("INSERT INTO Entries (Id, Code) VALUES (9, 'keep')");
        var options = new DbContextOptionsBuilder<RebuildContext>();
        if (server) options.UseZoneTreeSqlServer(_connection, b => b.EnableConflictRetries(6));
        else options.UseZoneTreeSql(_connection, b => b.EnableConflictRetries(6));
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = Enumerable.Range(0, 4).Select(async _ =>
        {
            await using var db = new RebuildContext(options.Options);
            await start.Task;
            await db.Database.MigrateAsync();
        }).ToArray();
        start.SetResult();
        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(45));
        Assert.That(first.Database.GetAppliedMigrations().Count(), Is.EqualTo(2));
        Assert.That(first.Database.SqlQueryRaw<int>("SELECT Units AS Value FROM Entries").Single(), Is.EqualTo(3));
    }

    [Test]
    public async Task ParallelPooledContextsReturnCleanSessions()
    {
        Seed();
        var settings = server ? _connection + ";Pooling=true;Max Sessions=3" : _connection;
        var builder = new DbContextOptionsBuilder<Shop>();
        if (server) builder.UseZoneTreeSqlServer(settings, o => o.UseNativeQueries(native));
        else builder.UseZoneTreeSql(settings, o => o.UseNativeQueries(native));
        var pool = new PooledDbContextFactory<Shop>(builder.Options, poolSize: 4);
        var find = EF.CompileAsyncQuery((Shop db, int id) => db.Products.Where(p => p.Id == id).Select(p => p.Name).Single());
        try
        {
            await Task.WhenAll(Enumerable.Range(0, 12).Select(worker => Task.Run(async () =>
            {
                for (int i = 0; i < 20; ++i)
                {
                    await using var db = await pool.CreateDbContextAsync();
                    var id = (worker + i) % 6 + 1;
                    Assert.That(db.Database.CurrentTransaction, Is.Null);
                    Assert.That(db.ChangeTracker.Entries(), Is.Empty);
                    await using var tx = await db.Database.BeginTransactionAsync();
                    Assert.That(await find(db, id), Is.EqualTo($"ab{id}"));
                    if (i % 2 == 0) await tx.CommitAsync();
                }
            }))).WaitAsync(TimeSpan.FromSeconds(45));
        }
        finally
        {
            if (server)
            {
                using var connection = new ZoneTreeSqlClientConnection(settings);
                ZoneTreeSqlClientConnection.ClearPool(connection);
            }
        }
    }

    [Test]
    public async Task DisconnectBeforeCommitRollsBackAndConnectionRecovers()
    {
        var endpoint = _server?.LocalEndPoints[0];
        await using (var db = new Shop(_options))
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            db.Add(new Product { Name = "interrupted" });
            await db.SaveChangesAsync();
            if (server)
            {
                await _server!.DisposeAsync();
                var error = Assert.ThrowsAsync<ZoneTreeSqlException>(() => tx.CommitAsync());
                Assert.That(error!.Code, Is.EqualTo(ZoneTreeSqlErrorCode.Connection));
            }
            else await db.Database.GetDbConnection().CloseAsync();
        }
        if (server)
        {
            var config = new ZoneTreeSqlServerOptions();
            config.EndPoints.Add((IPEndPoint)endpoint!);
            config.Databases["main"] = _store!;
            _server = await ZoneTreeSqlServer.StartAsync(config);
        }
        await using var recovered = new Shop(_options);
        Assert.That(await recovered.Products.CountAsync(), Is.Zero);
        recovered.Add(new Product { Name = "recovered" });
        Assert.That(await recovered.SaveChangesAsync(), Is.EqualTo(1));
    }
}

// Use the test assembly as a child process. Exit at the transaction boundary
// with no disposal, bypassing normal rollback, checkpoint and pool cleanup.
public sealed class CrashRecoveryTests
{
    public static int Main(string[] args)
    {
        if (args is not ["--crash-writer", var settings, var phase]) return 2;
        using var db = Open(settings);
        using var tx = db.Database.BeginTransaction();
        db.AddRange(Enumerable.Range(1, 80).Select(i => new Product { Name = $"row-{i}" }));
        db.SaveChanges();
        if (phase == "after") tx.Commit();
        if (phase == "race")
        {
            // Race process exit against the commit. Scheduling can make either
            // outcome durable, but a subset of the transaction is never valid.
            using var start = new Barrier(2);
            var exit = new Thread(() =>
            {
                start.SignalAndWait();
                Thread.Sleep(1);
                Environment.Exit(73);
            });
            exit.Start();
            start.SignalAndWait();
            tx.Commit();
            exit.Join();
        }
        Environment.Exit(73);
        return 0;
    }

    private static Shop Open(string settings)
        => new(new DbContextOptionsBuilder<Shop>().UseZoneTreeSql(settings).Options);

    [TestCase(true, "before")]
    [TestCase(false, "before")]
    [TestCase(true, "after")]
    [TestCase(false, "after")]
    [TestCase(true, "race")]
    [TestCase(false, "race")]
    public async Task AbruptExitAtCommitBoundary(bool singleFile, string phase)
    {
        var directory = Directory.CreateTempSubdirectory("ef-recovery-");
        try
        {
            var path = Path.Combine(directory.FullName, singleFile ? "db.ztdb" : "store");
            var settings = $"Data Source={path};Single File={singleFile};Pooling=false";
            using (var db = Open(settings))
            {
                db.Database.EnsureCreated();
                db.Add(new Product { Name = "committed" });
                db.SaveChanges();
            }
            using var child = Process.Start(new ProcessStartInfo("dotnet")
            {
                ArgumentList = { typeof(Shop).Assembly.Location, "--crash-writer", settings, phase },
                WorkingDirectory = directory.FullName,
                UseShellExecute = false
            })!;
            try { await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(45)); }
            finally { if (!child.HasExited) child.Kill(entireProcessTree: true); }
            Assert.That(child.ExitCode, Is.EqualTo(73));
            using var recovered = Open(settings);
            var count = recovered.Products.Count();
            if (phase == "race") Assert.That(count, Is.AnyOf(1, 81));
            else Assert.That(count, Is.EqualTo(phase == "after" ? 81 : 1));
            Assert.That(recovered.Products.Single(x => x.Id == 1).Name, Is.EqualTo("committed"));
        }
        finally { directory.Delete(recursive: true); }
    }
}
