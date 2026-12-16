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

public partial class ProviderTests
{
    [Test]
    public async Task TranslatedCharacterCodesAndIntegerText()
    {
        _db.AddRange(new Product { Name = "3", Revision = -15 }, new Product { Name = "Ω", Revision = 42 },
            new Product { Name = "" });
        await _db.SaveChangesAsync();
        Assert.That(await _db.Products.CountAsync(p => (int)p.Name.FirstOrDefault() == 51 &&
            p.Revision.ToString() == "-15"), Is.EqualTo(1));
        Assert.That(_db.Products.Count(p => (long)p.Name.LastOrDefault() == 937), Is.EqualTo(1));
        Assert.That(_db.Products.Count(p => (int)p.Name.FirstOrDefault() == 0), Is.EqualTo(1));
        Assert.That(_db.Products.Where(p => p.Name == "").Select(p => p.Name.LastOrDefault()).Single(), Is.EqualTo(default(char)));
    }

    [Test]
    public async Task TranslatedTimestampDifferenceRetainsSignedTicks()
    {
        var stamp = new DateTime(2026, 1, 2).AddTicks(37);
        var later = stamp.AddTicks(115);
        _db.Add(new Product { Name = "tick", Created = stamp });
        await _db.SaveChangesAsync();
        Assert.That(_db.Products.Count(p => (p.Created - later).Ticks == -115), Is.EqualTo(1));
        Assert.That(await _db.Products.Select(p => later - p.Created).SingleAsync(), Is.EqualTo(TimeSpan.FromTicks(115)));
        Assert.That(_db.Products.Count(p => (p.Created - new DateTime(2026, 1, 2)).Ticks == 37), Is.EqualTo(1));
        Assert.That(await _db.Products.Where(p => p.Created.AddTicks(5) - p.Created == TimeSpan.FromTicks(5))
            .CountAsync(), Is.EqualTo(1));
    }

    [Test]
    public async Task TranslatedExclusiveOrPreservesSignsAndNulls()
    {
        _db.AddRange(new Product { Name = "one", Revision = -7, Group = 9, Active = true },
            new Product { Name = "two", Revision = 8 });
        await _db.SaveChangesAsync();
        var mask = 13;
        Assert.That(await _db.Products.CountAsync(p => (p.Revision ^ mask) == (-7 ^ 13)), Is.EqualTo(1));
        Assert.That(_db.Products.OrderBy(p => p.Id).Select(p => p.Group ^ mask).ToArray(),
            Is.EqualTo(new int?[] { 9 ^ 13, null }));
        Assert.That(_db.Products.Count(p => p.Active ^ (p.Revision < 0)), Is.Zero);
        Assert.That(_db.Products.OrderBy(p => p.Id)
            .Select(p => (p.Group.HasValue ? (bool?)p.Active : null) ^ (bool?)true).ToArray(),
            Is.EqualTo(new bool?[] { false, null }));
    }

    [Test]
    public async Task MoreServerSideMethods()
    {
        var date = new DateOnly(2024, 1, 31);
        var created = new DateTime(2024, 2, 29, 23, 45, 59, 123);
        var clock = TimeOnly.FromDateTime(created);
        _db.AddRange(new Product { Name = "x.y", Day = date, Time = clock, Created = created, Data = [0xAA, 2, 0xFE] },
            new Product { Name = "\t\u2002\u00a0 " });
        _db.SaveChanges();
        _db.ChangeTracker.Clear();
        var offset = 1;
        var start = new TimeOnly(23, 0);
        var end = new TimeOnly(1, 0);
        Assert.That(_db.Products.Where(x => x.Day.AddMonths(offset) == new DateOnly(2024, 2, 29))
            .Select(x => x.Id).Single(), Is.EqualTo(1));
        Assert.That(await _db.Products.CountAsync(x => x.Day.AddDays(-1).Day == 30
            && x.Created.AddYears(1).Day == 28 && x.Created.AddMilliseconds(10).Millisecond == 133), Is.EqualTo(1));
        Assert.That(await _db.Products.CountAsync(x => x.Time.IsBetween(start, end)
            && x.Time.AddMinutes(30).Hour == 0 && x.Time.Millisecond == 123), Is.EqualTo(1));
        Assert.That(_db.Products.Count(x => x.Time.IsBetween(start, start)), Is.Zero);
        Assert.That(await _db.Products.CountAsync(x => x.Created.AddHours(1.5).Day == 1
            && TimeOnly.FromDateTime(x.Created) == clock), Is.EqualTo(1));
        Assert.That(_db.Products.Count(x => string.IsNullOrWhiteSpace(x.Name)), Is.EqualTo(1));
        Assert.That(_db.Products.Count(x => x.Name.Contains('.') && x.Name.EndsWith('y')), Is.EqualTo(1));
        Assert.That(_db.Products.Count(x => Convert.ToHexStringLower(x.Data!) == "aa02fe"), Is.EqualTo(1));
        Assert.That(_db.Products.Count(x => Math.Log2(x.Id) == 1), Is.EqualTo(1));
    }
}
