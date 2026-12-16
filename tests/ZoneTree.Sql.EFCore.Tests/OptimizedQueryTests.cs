using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Scaffolding;
using Microsoft.EntityFrameworkCore.Scaffolding.Metadata;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace ZoneTree.Sql.EFCore.Tests;

public partial class ProviderTests
{
    private sealed record ProductInfo(string Name, decimal Price, int? Group);

    [Test]
    public async Task CompiledProjectionChecksCardinalityAndReleasesResources()
    {
        Seed();
        var find = EF.CompileQuery((Shop s, int id) => s.Products.Where(p => p.Id == id)
            .Select(p => new ProductInfo(p.Name, p.Price, p.Group)).SingleOrDefault());
        var single = EF.CompileAsyncQuery((Shop s, int? group) => s.Products.Where(p => p.Group == group)
            .Select(p => p.Id).Single());
        var first = EF.CompileAsyncQuery((Shop s, int? group) => s.Products.Where(p => p.Group == group)
            .OrderBy(p => p.Id).Select(p => p.Id).FirstOrDefault());
        Assert.That(find(_db, 1), Is.EqualTo(new ProductInfo("ab1", 1m, null)));
        Assert.That(find(_db, -1), Is.Null);
        Assert.ThrowsAsync<InvalidOperationException>(async () => await single(_db, null));
        Assert.ThrowsAsync<InvalidOperationException>(async () => await single(_db, 9));
        Assert.Throws<InvalidOperationException>(() => _db.Products.Select(x => x.Id).Single());
        Assert.Throws<InvalidOperationException>(() => _db.Products.Where(x => x.Id < 0).Select(x => x.Id).First());
        for (int i = 0; i < 3; ++i)
        {
            Assert.That(await first(_db, 2), Is.EqualTo(2));
            Assert.That(await first(_db, null), Is.EqualTo(1));
            Assert.That(await first(_db, 9), Is.Zero);
        }
        Assert.That(find(_db, 2)!.Group, Is.EqualTo(2));
        Assert.That(_db.ChangeTracker.Entries(), Is.Empty);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.CatchAsync<OperationCanceledException>(async () =>
            await _db.Products.Select(p => p.Id).FirstAsync(cts.Token));
        Assert.That(find(_db, 4)!.Name, Is.EqualTo("ab4"));
    }

    [Test]
    public async Task CompiledQueryReusesPlanAcrossConnectionsAndDiagnostics()
    {
        Seed();
        var get = EF.CompileAsyncQuery((Shop db, int id) => db.Products
            .Where(x => x.Id == id).Select(x => x.Name).Single());
        Assert.That(await get(_db, 1), Is.EqualTo("ab1"));
        var interceptor = new RewriteId();
        await using var other = new Shop(new DbContextOptionsBuilder<Shop>(_options)
            .UseModel(_db.Model).AddInterceptors(interceptor).Options);
        Assert.That(await get(other, 1), Is.EqualTo("ab3"));
        Assert.That(interceptor.Count, Is.EqualTo(1));
        await Task.WhenAll(Enumerable.Range(1, 6).Select(async id =>
        {
            await using var independent = new Shop(_options);
            Assert.That(await get(independent, id), Is.EqualTo($"ab{id}"));
        }));
    }

    [Test]
    public async Task CriticalSectionFlowsAcrossAwaitAndRejectsOtherCallers()
    {
        var guard = _db.GetService<IConcurrencyDetector>();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var concurrent = Task.Run(async () =>
        {
            await start.Task;
            Assert.Throws<InvalidOperationException>(() => _db.Products.Select(x => x.Id).FirstOrDefault());
        });
        using (guard.EnterCriticalSection())
        {
            start.SetResult();
            await concurrent;
            using (guard.EnterCriticalSection())
                Assert.That(await _db.Products.CountAsync(), Is.Zero);
        }
        Assert.That(await Task.Run(() => _db.Products.Count()), Is.Zero);
    }

    [Test]
    public void ScaffoldGeneratedColumnsViewsAndPartialIndexes()
    {
        _db.Database.ExecuteSqlRaw("""
            CREATE TABLE Pricing(Id INTEGER PRIMARY KEY, Units INTEGER, Cost INTEGER,
              Total INTEGER GENERATED ALWAYS AS (Units * Cost) STORED);
            CREATE INDEX IX_Cost ON Pricing(Cost DESC) WHERE Units > 0;
            CREATE VIEW PriceView AS SELECT Id, Total FROM Pricing;
            CREATE TRIGGER TrackUnits AFTER INSERT ON Pricing BEGIN SELECT 1; END;
            """);
        var services = new ServiceCollection();
        if (server) new ZoneTreeServerDesignServices().ConfigureDesignTimeServices(services);
        else new ZoneTreeDesignServices().ConfigureDesignTimeServices(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var factory = scope.ServiceProvider.GetRequiredService<IDatabaseModelFactory>();
        var model = factory.Create(_connection, new DatabaseModelFactoryOptions());
        var table = model.Tables.Single(t => t.Name == "Pricing");
        var total = table.Columns.Single(c => c.Name == "Total");
        Assert.That(total.ComputedColumnSql, Is.EqualTo("Units * Cost"));
        Assert.That(total.IsStored, Is.True);
        Assert.That(table.Triggers.Single().Name, Is.EqualTo("TrackUnits"));
        Assert.That(table.Indexes.Single().Filter, Is.EqualTo("Units > 0"));
        Assert.That(table.Indexes.Single().IsDescending, Is.EqualTo(new[] { true }));
        Assert.That(model.Tables.OfType<DatabaseView>().Single().Columns.Select(c => c.Name),
            Is.EqualTo(new[] { "Id", "Total" }));
    }

    [Test]
    public void FlatRangeSupportsInspectionEarlyExitAndReuse()
    {
        Seed();
        var query = _db.Products.OrderBy(x => x.Id).Select(x => x.Name);
        Assert.That(query.ToQueryString(), Does.Contain("ORDER BY"));
        using (var command = query.CreateDbCommand())
            Assert.That(command.CommandText, Does.Contain("Products"));
        using (var rows = query.GetEnumerator())
        {
            Assert.That(rows.MoveNext(), Is.True);
            Assert.That(rows.Current, Is.EqualTo("ab1"));
        }
        var values = query.ToArray();
        Assert.That(values, Has.Length.EqualTo(_db.Products.Count()));
        Assert.That(query.ToArray(), Is.EqualTo(values));
    }
}
