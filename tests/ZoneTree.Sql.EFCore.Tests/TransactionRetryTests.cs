using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NUnit.Framework;

namespace ZoneTree.Sql.EFCore.Tests;

public partial class ProviderTests
{
    // Inject only at the second command. The first update reaches the
    // real database, so replay without rollback would increment twice.
    private sealed class InterruptSecondWrite(CancellationTokenSource? cancel) : DbCommandInterceptor
    {
        public int Writes { get; private set; }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (++Writes == 2)
            {
                if (cancel == null) throw new ZoneTreeSqlException(ZoneTreeSqlErrorCode.Busy, "write conflict");
                cancel.Cancel();
                cancellationToken.ThrowIfCancellationRequested();
            }
            return ValueTask.FromResult(result);
        }
    }

    private sealed class TransactionEvents : DbTransactionInterceptor
    {
        public List<string> Events { get; } = [];

        public override Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            Events.Add("rollback");
            return Task.CompletedTask;
        }

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            Events.Add("commit");
            return Task.CompletedTask;
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task OnlyConflictsReplayTheEntireTransaction(bool cancel)
    {
        _db.Add(new Product { Name = "original" });
        await _db.SaveChangesAsync();

        using var cts = new CancellationTokenSource();
        var commands = new InterruptSecondWrite(cancel ? cts : null);
        var transactions = new TransactionEvents();
        var builder = new DbContextOptionsBuilder<Shop>(_options).AddInterceptors(commands, transactions);
        new ZoneTreeSqlDbContextOptionsBuilder(builder).EnableConflictRetries(2, TimeSpan.Zero);
        await using var db = new Shop(builder.Options);
        var strategy = db.Database.CreateExecutionStrategy();

        async Task Write(CancellationToken token)
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);
            try
            {
                await db.Database.ExecuteSqlRawAsync("UPDATE Products SET Revision = Revision + 1", token);
                await db.Database.ExecuteSqlRawAsync("UPDATE Products SET Name = 'finished'", token);
                await tx.CommitAsync(token);
            }
            catch
            {
                await tx.RollbackAsync(CancellationToken.None);
                throw;
            }
        }

        if (cancel)
        {
            var error = Assert.CatchAsync<OperationCanceledException>(() => strategy.ExecuteAsync(Write, cts.Token));
            Assert.That(error!.CancellationToken, Is.EqualTo(cts.Token));
        }
        else
            await strategy.ExecuteAsync(Write, cts.Token);

        Assert.That(db.Database.CurrentTransaction, Is.Null);
        Assert.That(commands.Writes, Is.EqualTo(cancel ? 2 : 4));
        Assert.That(transactions.Events, Is.EqualTo(cancel ? new[] { "rollback" } : new[] { "rollback", "commit" }));
        var saved = await db.Products.AsNoTracking().SingleAsync();
        Assert.That(saved.Name, Is.EqualTo(cancel ? "original" : "finished"));
        Assert.That(saved.Revision, Is.EqualTo(cancel ? 0 : 1));
    }
}
