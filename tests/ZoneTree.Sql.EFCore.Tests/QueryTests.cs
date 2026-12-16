using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace ZoneTree.Sql.EFCore.Tests;

public partial class ProviderTests
{
    private void Seed()
    {
        _db.AddRange(Enumerable.Range(1, 6).Select(i => new Product
        {
            Name = "ab" + i, Price = i, Active = i % 2 == 0, Group = i % 2 == 0 ? 2 : null
        }));
        _db.SaveChanges();
        _db.ChangeTracker.Clear();
    }

    [Test]
    public async Task Collections()
    {
        Seed();
        int[] ids = [1, 3];
        var query = _db.Products.Where(x => ids.Contains(x.Id));
        Assert.That(query.ToQueryString(), Does.Contain(" IN @"));
        Assert.That(await query.CountAsync(), Is.EqualTo(2));
        ids = [];
        Assert.That(query.Count(), Is.Zero);
        ids = [2, 3, 5, 6];
        Assert.That(query.Count(), Is.EqualTo(4));
        Assert.That(await _db.Products.CountAsync(x => !ids.Contains(x.Id)), Is.EqualTo(2));
        int?[] nullable = [null, 3];
        Assert.That(_db.Products.Count(x => nullable.Contains(x.Group)), Is.EqualTo(3));
        Assert.That(_db.Products.Count(x => !nullable.Contains(x.Group)), Is.EqualTo(3));
        string?[] names = ["ab1", null];
        Assert.That(_db.Products.Where(x => names.Contains(x.Name)).ToQueryString(), Does.Contain(" IN @"));
        Assert.That(_db.Products.Count(x => !names.Contains(x.Name)), Is.EqualTo(5));
        Assert.That(_db.Products.OrderBy(x => x.Id).Select(x => names.Contains(x.Name)).ToList(),
            Is.EqualTo(new[] { true, false, false, false, false, false }));
    }

    [Test]
    public async Task AggregatesAndBulkCommands()
    {
        Seed();
        var result = await _db.Products.GroupBy(p => p.Active).Select(g => new
            { Active = g.Key, Total = g.Sum(p => p.Price) }).OrderBy(x => x.Total).ToListAsync();
        Assert.That(result.Select(x => x.Total), Is.EqualTo(new[] { 9m, 12m }));
        Assert.That(await _db.Products.Where(x => x.Active)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Price, x => x.Price + 1m)), Is.EqualTo(3));
        Assert.That(await _db.Products.Where(x => x.Price < 3m).ExecuteDeleteAsync(), Is.EqualTo(1));
        Assert.That(await _db.Products.SumAsync(p => p.Price), Is.EqualTo(23m));
    }

    [Test]
    public async Task CompiledAndRaw()
    {
        Seed();
        var lookup = EF.CompileQuery((Shop s, decimal threshold) =>
            s.Products.AsNoTracking().Where(p => p.Price >= threshold).OrderBy(p => p.Id).Select(x => x.Name));
        Assert.That(lookup(_db, 4m), Is.EqualTo(new[] { "ab4", "ab5", "ab6" }));
        Assert.That(lookup(_db, 5m), Is.EqualTo(new[] { "ab5", "ab6" }));
        var id = 4;
        var item = await _db.Products.FromSql($"SELECT * FROM Products WHERE Id = {id}").SingleAsync();
        Assert.That(item.Name, Is.EqualTo("ab4"));
        var scalar = await _db.Database.SqlQuery<int>($"SELECT {id} AS Value").SingleAsync();
        Assert.That(scalar, Is.EqualTo(4));
    }
}

public partial class ProviderTests
{
    [Test]
    public async Task StringAndDateExpressions()
    {
        Seed();
        var prefix = "ab";
        var rows = await _db.Products.Where(x => x.Name.StartsWith(prefix) && x.Name.EndsWith("6")
            && x.Name.Contains("b") && x.Name.Length == 3 && x.Created.Year == 2025
            && x.Day.Month == 6 && x.Time.Hour == 12)
            .Select(x => x.Name.Substring(1).ToUpper() + "-x").ToListAsync();
        Assert.That(rows, Is.EqualTo(new[] { "B6-x" }));
        Assert.That(_db.Products.Count(x => x.Name.Contains("%")), Is.Zero);
    }
}
