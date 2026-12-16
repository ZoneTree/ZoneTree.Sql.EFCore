using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using NUnit.Framework;

namespace ZoneTree.Sql.EFCore.Tests;

public partial class ProviderTests
{
    [Test]
    public async Task DuplicateKeyLeavesNoPartialChanges()
    {
        await using var tx = await _db.Database.BeginTransactionAsync();
        _db.Products.Add(new Product { Name = "preserved" });
        await _db.SaveChangesAsync();
        _db.AddRange(new Product { Name = "rollback" }, new Product { Name = "preserved" });
        var error = Assert.ThrowsAsync<DbUpdateException>(() => _db.SaveChangesAsync());
        Assert.That(error!.GetBaseException(), Is.InstanceOf<ZoneTreeSqlException>());
        _db.ChangeTracker.Clear();
        Assert.That(await _db.Products.Select(x => x.Name).SingleAsync(), Is.EqualTo("preserved"));
        await tx.CommitAsync();
    }

    [Test]
    public async Task StreamEarlyExitCancellationAndReuse()
    {
        _db.AddRange(Enumerable.Range(1, 150).Select(i => new Product
            { Name = $"Stream-{i}", Data = Enumerable.Repeat((byte)i, 8192).ToArray() }));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        using var cts = new CancellationTokenSource();
        var query = _db.Products.AsNoTracking().OrderBy(x => x.Id).AsAsyncEnumerable();
        await _db.Database.OpenConnectionAsync();
        await using (var rows = query.GetAsyncEnumerator(cts.Token))
        {
            Assert.That(await rows.MoveNextAsync(), Is.True);
            Assert.That(rows.Current.Data, Has.Length.EqualTo(8192));
            cts.Cancel();
            Assert.CatchAsync<OperationCanceledException>(async () => await rows.MoveNextAsync());
        }
        await foreach (var item in query)
        {
            Assert.That(item.Name, Is.EqualTo("Stream-1"));
            break;
        }
        Assert.That(await _db.Products.CountAsync(), Is.EqualTo(150));
        await _db.Database.CloseConnectionAsync();
    }

    [Test]
    public async Task ReaderUsesRequestedPathAndReleasesItsLease()
    {
        var connection = _db.GetService<IRelationalConnection>();
        var command = _db.GetService<IRelationalCommandBuilderFactory>().Create().Append("SELECT 123").Build();
        for (int i = 0; i < 2; i++)
        {
            await using var reader = await command.ExecuteReaderAsync(new RelationalCommandParameterObject(
                connection, null, null, _db, null, CommandSource.LinqQuery));
            var expected = native ? server ? "ServerReader" : "EmbeddedReader"
                : server ? "ZoneTreeSqlClientDataReader" : "ZoneTreeSqlDataReader";
            Assert.That(reader.DbDataReader.GetType().Name, Is.EqualTo(expected));
            Assert.That(reader.DbDataReader.HasRows, Is.True);
            Assert.That(reader.DbDataReader.FieldCount, Is.EqualTo(1));
            Assert.That(await reader.ReadAsync(), Is.True);
            Assert.That(reader.DbDataReader.GetInt32(0), Is.EqualTo(123));
        }
    }

    [Test]
    public async Task CommandInterceptorCanRewriteAParameter()
    {
        Seed();
        var interceptor = new RewriteId();
        await using var context = new Shop(new DbContextOptionsBuilder<Shop>(_options)
            .AddInterceptors(interceptor).Options);
        var id = 1;
        var item = await context.Products.SingleAsync(x => x.Id == id);
        Assert.That(item.Id, Is.EqualTo(3));
        Assert.That(interceptor.Count, Is.EqualTo(1));
    }

    private sealed class RewriteId : DbCommandInterceptor
    {
        public int Count { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Count++;
            command.Parameters[0].Value = 3;
            return new(result);
        }
    }

    [Test]
    public async Task IndependentSessionsCanReadConcurrently()
    {
        Seed();
        await Task.WhenAll(Enumerable.Range(1, 8).Select(async i =>
        {
            await using var db = new Shop(_options);
            for (int j = 0; j < 5; j++)
            {
                var id = 1 + (i + j) % 6;
                var item = await db.Products.AsNoTracking().SingleAsync(p => p.Id == id);
                Assert.That(item.Price, Is.EqualTo(id));
            }
        }));
    }
}

public sealed class EmbeddedTests
{
    [TestCase(true)]
    [TestCase(false)]
    public async Task ReopenOnDisk(bool singleFile)
    {
        var directory = Directory.CreateTempSubdirectory("ef-zonetree-");
        try
        {
            var path = Path.Combine(directory.FullName, singleFile ? "test.ztdb" : "db");
            var connectionString = $"Data Source={path};Single File={singleFile};Pooling=false";
            var options = new DbContextOptionsBuilder<Shop>().UseZoneTreeSql(connectionString).Options;
            await using (var writer = new Shop(options))
            {
                Assert.That(await writer.Database.EnsureCreatedAsync(), Is.True);
                writer.Add(new Product { Name = "stored" });
                await writer.SaveChangesAsync();
            }
            await using var reader = new Shop(options);
            Assert.That(reader.Database.EnsureCreated(), Is.False);
            Assert.That((await reader.Products.SingleAsync()).Name, Is.EqualTo("stored"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Test]
    public async Task PooledContextsResetPrivateMemory()
    {
        var pool = new PooledDbContextFactory<Shop>(
            new DbContextOptionsBuilder<Shop>().UseZoneTreeSql("Data Source=:memory:").Options, poolSize: 1);
        for (int i = 0; i < 2; i++)
        {
            await using var db = await pool.CreateDbContextAsync();
            Assert.That(await db.Database.EnsureCreatedAsync(), Is.True);
            db.Add(new Product { Name = "first" });
            await db.SaveChangesAsync();
            Assert.That(db.Products.Count(), Is.EqualTo(1));
        }
    }
}

public partial class ProviderTests
{
    [Test]
    public async Task ClientKeyInsertsUseOneValuesListAndRespectBatchSize()
    {
        var capture = new CaptureWrites();
        var builder = new DbContextOptionsBuilder<Shop>(_options).AddInterceptors(capture);
        new ZoneTreeSqlDbContextOptionsBuilder(builder).MaxBatchSize(3);
        using var db = new Shop(builder.Options);
        db.AddRange(Enumerable.Range(1, 5).Select(i => new Product { Id = i, Name = $"client-{i}" }));
        Assert.That(db.SaveChanges(), Is.EqualTo(5));
        Assert.That(capture.Commands, Has.Count.EqualTo(2));
        foreach (var sql in capture.Commands)
        {
            Assert.That(sql.Split("INSERT INTO"), Has.Length.EqualTo(2));
            Assert.That(sql, Does.Contain("), ("));
        }
        Assert.That(await _db.Products.CountAsync(), Is.EqualTo(5));
    }

    private sealed class CaptureWrites : DbCommandInterceptor
    {
        public List<string> Commands { get; } = [];

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Commands.Add(command.CommandText);
            return result;
        }
    }
}

public partial class ProviderTests
{
    [Test]
    public void ConflictRetriesAreOptInAndDoNotReplayConnectionLoss()
    {
        Assert.That(_db.Database.CreateExecutionStrategy().RetriesOnFailure, Is.False);
        var builder = new DbContextOptionsBuilder<Shop>(_options);
        new ZoneTreeSqlDbContextOptionsBuilder(builder).EnableConflictRetries(2, TimeSpan.Zero);
        using var db = new Shop(builder.Options);
        var strategy = db.Database.CreateExecutionStrategy();
        int attempts = 0;
        strategy.Execute(() =>
        {
            if (++attempts == 1) throw new ZoneTreeSqlException(ZoneTreeSqlErrorCode.Busy, "write conflict");
        });
        Assert.That(attempts, Is.EqualTo(2));
        attempts = 0;
        Assert.Throws<ZoneTreeSqlException>(() => strategy.Execute(() =>
        {
            ++attempts;
            throw new ZoneTreeSqlException(ZoneTreeSqlErrorCode.Connection, "commit outcome unknown");
        }));
        Assert.That(attempts, Is.EqualTo(1));
    }
}

public partial class ProviderTests
{
    [Test]
    public async Task BatchedReturningPropagatesGeneratedKeysAcrossBatchesAndDependents()
    {
        var items = Enumerable.Range(1, 145).Select(i => new Product
        {
            Name = $"item-{i}", Lines = [new OrderLine { Quantity = i }]
        }).ToArray();
        _db.AddRange(items);
        Assert.That(await _db.SaveChangesAsync(), Is.EqualTo(items.Length * 2));
        Assert.That(items.Select(i => i.Id).Distinct().Count(), Is.EqualTo(items.Length));
        var byKey = items.ToDictionary(i => i.Id, i => i.Name);
        _db.ChangeTracker.Clear();
        var rows = await _db.Lines.Select(x => new { x.ProductId, x.Product.Name, x.Quantity }).ToArrayAsync();
        Assert.That(rows, Has.Length.EqualTo(items.Length));
        foreach (var row in rows)
        {
            Assert.That(row.Name, Is.EqualTo(byKey[row.ProductId]));
            Assert.That(row.Name, Is.EqualTo($"item-{row.Quantity}"));
        }
    }

    [Test]
    public void OneReturningClausePerInsertGroup()
    {
        var capture = new CaptureWrites();
        using var db = new Shop(new DbContextOptionsBuilder<Shop>(_options).AddInterceptors(capture).Options);
        db.AddRange(Enumerable.Range(1, 5).Select(i => new Product { Name = $"generated-{i}" }));
        Assert.That(db.SaveChanges(), Is.EqualTo(5));
        var sql = capture.Commands.Single();
        Assert.That(sql.Split("INSERT INTO"), Has.Length.EqualTo(2));
        Assert.That(sql.Split("RETURNING"), Has.Length.EqualTo(2));
        Assert.That(sql, Does.Contain("), ("));
    }
}

public partial class ProviderTests
{
    [Test]
    public async Task SingleStatementConcurrencyFailureLeavesConnectionUsable()
    {
        var item = new Product { Name = "before" };
        _db.Add(item);
        await _db.SaveChangesAsync();
        await _db.Products.ExecuteUpdateAsync(b => b.SetProperty(p => p.Revision, 5));
        item.Name = "stale";
        var update = Assert.Throws<DbUpdateConcurrencyException>(() => _db.SaveChanges());
        Assert.That(update!.Entries.Single().Entity, Is.SameAs(item));
        _db.Remove(item);
        Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => _db.SaveChangesAsync());
        _db.ChangeTracker.Clear();
        var value = await _db.Products.Select(x => new { x.Name, x.Revision }).SingleAsync();
        Assert.That(value.Name, Is.EqualTo("before"));
        Assert.That(value.Revision, Is.EqualTo(5));
    }
}
