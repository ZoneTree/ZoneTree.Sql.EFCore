using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace ZoneTree.Sql.EFCore.Tests;

public partial class ProviderTests
{
    private DocumentContext Documents()
    {
        var builder = new DbContextOptionsBuilder<DocumentContext>();
        if (server) builder.UseZoneTreeSqlServer(_connection, o => o.UseNativeQueries(native));
        else builder.UseZoneTreeSql(_connection, o => o.UseNativeQueries(native));
        var db = new DocumentContext(builder.Options);
        db.Database.ExecuteSqlRaw(db.Database.GenerateCreateScript());
        return db;
    }

    [Test]
    public async Task InstantComparisonPreservesOffsetsAndTicks()
    {
        await using var db = Documents();
        var instant = new DateTimeOffset(2025, 1, 1, 0, 30, 0, TimeSpan.FromHours(2)).AddTicks(1234567);
        var utc = instant.ToUniversalTime();
        var later = utc.AddTicks(1).ToOffset(TimeSpan.FromHours(-7));
        db.AddRange(new Document { Event = instant }, new Document { Event = later });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var match = await db.Documents.SingleAsync(x => x.Event == utc);
        Assert.That(match.Event.EqualsExact(instant), Is.True);
        Assert.That(db.Documents.Count(x => x.Event > utc), Is.EqualTo(1));
        Assert.That(db.Documents.OrderBy(x => x.Event).Select(x => x.Event).First(), Is.EqualTo(instant));
        DateTimeOffset[] list = [utc];
        Assert.That(db.Documents.Count(x => list.Contains(x.Event)), Is.EqualTo(1));
        Assert.That(db.Documents.Count(x => x.Event.UtcDateTime == utc.UtcDateTime && x.Event.Hour == 0 &&
            x.Event.Microsecond == 456 && x.Event.Nanosecond == 700), Is.EqualTo(1));
    }

    [Test]
    public async Task BlobOperators()
    {
        byte[] bytes = [0, 255];
        _db.AddRange(new Product { Name = "blob", Data = bytes }, new Product { Name = "null" },
            new Product { Name = "empty", Data = [] });
        await _db.SaveChangesAsync();
        Assert.That(await _db.Products.CountAsync(x => x.Data!.Length == 2 && x.Data.SequenceEqual(bytes)), Is.EqualTo(1));
        Assert.That(_db.Products.Count(x => x.Data!.SequenceEqual(new byte[] { 0, 255 })), Is.EqualTo(1));
        Assert.That(_db.Products.Count(x => x.Data!.Length == 0), Is.EqualTo(1));
    }

    [Test]
    public async Task RoundingUsesDotNetMidpoints()
    {
        decimal[] prices = [1.225m, 1.235m, -1.225m, -1.235m, 2.5m, 3.5m, 0.125m];
        _db.AddRange(prices.Select(p => new Product { Name = p.ToString(), Price = p }));
        await _db.SaveChangesAsync();
        Assert.That(await _db.Products.CountAsync(x => Math.Round(x.Price, 2) == 1.22m), Is.EqualTo(1));
        Assert.That(_db.Products.Count(x => Math.Round(x.Price, 2, MidpointRounding.AwayFromZero) == 1.23m), Is.EqualTo(1));
        Assert.That(_db.Products.Count(x => Math.Round((double)x.Price, 2) == 0.12), Is.EqualTo(1));
        Assert.That(_db.Products.OrderBy(x => x.Id).Select(x => Math.Round(x.Price, 2)).ToArray(),
            Is.EqualTo(prices.Select(p => Math.Round(p, 2))));
    }

    [Test]
    public async Task StoredPrimitiveCollections()
    {
        await using var db = Documents();
        db.AddRange(new Document { Scores = Enumerable.Range(1, 12).ToList(), Tags = ["abc", "def"] }, new Document());
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        Assert.That(await db.Documents.CountAsync(x => x.Scores.Contains(12)), Is.EqualTo(1));
        Assert.That(db.Documents.Count(x => x.Scores.Any(i => i > 5) && x.Tags.Contains("abc")), Is.EqualTo(1));
        Assert.That(db.Documents.Count(x => x.Scores[10] == 11), Is.EqualTo(1));
        var item = db.Documents.Single(x => x.Tags.Length == 2);
        item.Scores.Add(13);
        await db.SaveChangesAsync();
        Assert.That(db.Documents.Count(x => x.Scores.Contains(13)), Is.EqualTo(1));
    }

    [Test]
    public async Task JsonFunctionsAcceptParameterizedPaths()
    {
        await using var db = Documents();
        db.AddRange(new Document { ExtraJson = """{"rows":[{"x":41},{"x":42}]}""" }, new Document());
        await db.SaveChangesAsync();
        var path = "$.rows[1].x";
        Assert.That(await db.Documents.CountAsync(x => EF.Functions.JsonValid(x.ExtraJson) == true &&
            EF.Functions.JsonArrayLength(x.ExtraJson, "$.rows") == 2 &&
            EF.Functions.JsonExtract(x.ExtraJson, path) == "42"), Is.EqualTo(1));
        Assert.That(db.Documents.Count(x => EF.Functions.JsonType(x.ExtraJson, "$.rows") == "array"), Is.EqualTo(1));
        Assert.That(db.Documents.Count(x => EF.Functions.JsonExtract(
            EF.Functions.JsonPatch(x.ExtraJson, """{"y":"ok"}"""), "$.y") == "ok"), Is.EqualTo(1));
    }

    [Test]
    public async Task JsonScalarValuesUseTheirDocumentEncoding()
    {
        await using var db = Documents();
        byte[] bytes = [0, 255];
        db.AddRange(new Document { Info = new Details { Bytes = bytes, Escaped = "value" } }, new Document());
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var query = db.Documents.Where(d => d.Info.Bytes == bytes && d.Info.Escaped == "value");
        Assert.That(await query.Select(d => d.Info.Bytes).SingleAsync(), Is.EqualTo(bytes));
        Assert.That(db.Documents.Count(d => d.Info.Bytes.SequenceEqual(new byte[] { 0, 255 })), Is.EqualTo(1));
        Assert.That(db.Documents.Count(d => d.Info.Bytes.Length == 2), Is.EqualTo(1));
        Assert.That(db.Documents.Count(d => d.Info.Bytes.Length == 0), Is.EqualTo(1));
    }

    [Test]
    public async Task CollectionIndexAndSetOperationsKeepElementPositionsAndDistinctValues()
    {
        await using var db = Documents();
        db.AddRange(new Document { Scores = [5, 6, 8], Info = new Details { Number = 1 } },
            new Document { Scores = [3], Info = new Details { Number = 4 } });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        int[] values = [6, 8];
        Assert.That(db.Documents.Count(d => values[d.Info.Number] == 8), Is.EqualTo(1));
        Assert.That(db.Documents.Count(d => d.Scores[d.Info.Number] == 6), Is.EqualTo(1));
        Assert.That(db.Documents.Count(d => d.Scores.Skip(1).Union(values).Count() == 2), Is.EqualTo(2));
        Assert.That(await db.Documents.CountAsync(d => EF.Parameter(values).Contains(d.Scores[1])), Is.EqualTo(1));
    }

    [Test]
    public async Task OwnedJsonCollectionPredicates()
    {
        await using var db = Documents();
        db.AddRange(new Document { History = [new Details { Label = "first" },
            new Details { Label = "last", Number = 27, Flag = true }] }, new Document());
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var index = 1;
        Assert.That(db.Documents.Count(x => x.History[index].Label == "last"), Is.EqualTo(1));
        Assert.That(await db.Documents.CountAsync(x => x.History.Any(i => i.Number > 20 && i.Flag)), Is.EqualTo(1));
        Assert.That(db.Documents.Count(x => x.History.Count == 2), Is.EqualTo(1));
    }

    [Test]
    public async Task TickPrecisionSurvivesCalendarArithmeticAndMidnight()
    {
        var before = new DateTime(1968, 2, 29, 23, 59, 59).AddTicks(9999999);
        var time = TimeOnly.FromDateTime(before);
        _db.Add(new Product { Name = "ticks", Created = before, Time = time, Day = DateOnly.FromDateTime(before) });
        await _db.SaveChangesAsync();
        var delta = TimeSpan.FromTicks(2);
        Assert.That(await _db.Products.CountAsync(x => x.Created.Ticks == before.Ticks &&
            x.Time.Microsecond == 999 && x.Created.Nanosecond == 900 && x.Day.DayNumber == DateOnly.FromDateTime(before).DayNumber),
            Is.EqualTo(1));
        Assert.That(_db.Products.Count(x => x.Created.AddTicks(2) == before.AddTicks(2)), Is.EqualTo(1));
        Assert.That(_db.Products.Count(x => x.Created.AddYears(1) == before.AddYears(1)), Is.EqualTo(1));
        Assert.That(_db.Products.Count(x => x.Time.Add(delta) == time.Add(delta)), Is.EqualTo(1));
        Assert.That(_db.Products.Count(x => TimeOnly.FromDateTime(x.Created) == time), Is.EqualTo(1));
    }
}
