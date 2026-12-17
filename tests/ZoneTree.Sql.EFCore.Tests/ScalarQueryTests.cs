using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using NUnit.Framework;

namespace ZoneTree.Sql.EFCore.Tests;

public partial class ProviderTests
{
    [Test]
    public async Task RawSqlValidatesTypedReads()
    {
        var db = _db.Database;
        Assert.Throws<InvalidCastException>(() => db.SqlQueryRaw<int>("SELECT 'invalid' AS Value").Single());
        Assert.ThrowsAsync<InvalidOperationException>(async () => await db.SqlQueryRaw<bool>("SELECT NULL AS Value").SingleAsync());
        Assert.That(await db.SqlQueryRaw<bool?>("SELECT NULL AS Value").SingleAsync(), Is.Null);
        Assert.That(db.SqlQueryRaw<int>("SELECT 42 AS Value").Single(), Is.EqualTo(42));
    }

    [Test]
    public void DriverInterruptIsCancellationOnlyWhenRequested()
    {
        var detector = _db.GetService<IExceptionDetector>();
        var interrupt = new ZoneTreeSqlException(ZoneTreeSqlErrorCode.Interrupt, "interrupted");
        var canceled = new CancellationToken(true);
        Assert.That(detector.IsCancellation(interrupt, canceled), Is.True);
        Assert.That(detector.IsCancellation(interrupt), Is.False);
        Assert.That(detector.IsCancellation(new InvalidOperationException(), canceled), Is.False);
        Assert.That(detector.IsCancellation(new TaskCanceledException()), Is.True);
    }

    [Test]
    public async Task ClockArithmeticPreservesTicksAndWrapsAtMidnight()
    {
        var time = new TimeOnly(0, 0).Add(TimeSpan.FromTicks(1234567));
        var day = new DateOnly(1900, 1, 1);
        _db.Add(new Product { Time = time, Day = day, Created = day.ToDateTime(time), Revision = -1 });
        await _db.SaveChangesAsync();
        var rows = _db.Products;
        var before = new TimeOnly(23, 59, 59);
        var expected = day.ToDateTime(time);
        Assert.That(await rows.CountAsync(x => (x.Time - before).Ticks == 11234567 &&
            x.Created.TimeOfDay.Ticks == 1234567 && x.Day.ToDateTime(x.Time) == expected), Is.EqualTo(1));
        Assert.That(rows.Count(x => new DateTime(1900, 1, 1).AddMinutes(x.Revision) == new DateTime(1899, 12, 31, 23, 59, 0)),
            Is.EqualTo(1));
        Assert.That(rows.Count(x => TimeOnly.FromTimeSpan(x.Time.ToTimeSpan()) == time), Is.EqualTo(1));
    }

    [Test]
    public async Task OffsetConstructorsCheckUtcBoundsBeforeComparingInstants()
    {
        var first = DateTime.MinValue.AddHours(14);
        var last = DateTime.MaxValue.AddHours(-14);
        _db.AddRange(
            new Product { Name = "before", Created = first.AddTicks(-1) },
            new Product { Name = "first", Created = first },
            new Product { Name = "last", Created = last },
            new Product { Name = "after", Created = last.AddTicks(1) });
        await _db.SaveChangesAsync();

        var lower = _db.Products.Where(p => p.Created >= first &&
            new DateTimeOffset(p.Created, new TimeSpan(14, 0, 0)) == DateTimeOffset.MinValue);
        var upper = _db.Products.Where(p => p.Created <= last &&
            new DateTimeOffset(p.Created, new TimeSpan(-14, 0, 0)) == DateTimeOffset.MaxValue);
        Assert.That((await lower.SingleAsync()).Name, Is.EqualTo("first"));
        Assert.That(upper.Single().Name, Is.EqualTo("last"));
    }

    [Test]
    public async Task ChangingOffsetChecksLocalClockBoundsAndPreservesTheLastTick()
    {
        await using var db = Documents();
        var first = DateTimeOffset.MinValue.AddHours(14);
        var last = DateTimeOffset.MaxValue.AddHours(-14);
        db.AddRange(new Document { Event = first.AddTicks(-1) }, new Document { Event = first },
            new Document { Event = last }, new Document { Event = last.AddTicks(1) });
        await db.SaveChangesAsync();

        var lower = db.Documents.Where(d => d.Event >= first && d.Event.ToOffset(new TimeSpan(-14, 0, 0)) == first);
        var upper = db.Documents.Where(d => d.Event <= last && d.Event.ToOffset(new TimeSpan(14, 0, 0)) == last);
        Assert.That((await lower.SingleAsync()).Event, Is.EqualTo(first));
        Assert.That(upper.Single().Event, Is.EqualTo(last));
    }

    [Test]
    public async Task PreEpochAndSignedDurations()
    {
        await using var db = Documents();
        var instant = DateTimeOffset.UnixEpoch.AddTicks(-1).ToOffset(TimeSpan.FromHours(2));
        var span = -new TimeSpan(1, 2, 3, 4, 5) - TimeSpan.FromTicks(1234);
        db.Add(new Document { Interval = span, Event = instant });
        await db.SaveChangesAsync();
        Assert.That(await db.Documents.CountAsync(x => x.Event.ToUnixTimeSeconds() == -1 &&
            x.Event.ToUnixTimeMilliseconds() == -1 && x.Interval.Hours == -2 && x.Interval.Microseconds == -123 &&
            x.Interval.Nanoseconds == -400 && x.Interval.TotalSeconds == span.TotalSeconds), Is.EqualTo(1));
        var query = db.Documents.Select(x => x.Event.ToOffset(new TimeSpan(-3, -30, 0)));
        Assert.That(query.ToQueryString(), Does.Contain("printf"));
        Assert.That((await query.SingleAsync()).EqualsExact(instant.ToOffset(new TimeSpan(-3, -30, 0))), Is.True);
    }

    [Test]
    public async Task BinarySearchAndIndexUseRawBytes()
    {
        byte value = 255;
        _db.AddRange(new Product { Name = "x", Data = [0, 255, 128], Revision = 2 },
            new Product { Name = "empty", Data = [] }, new Product { Name = "null" });
        await _db.SaveChangesAsync();
        Assert.That(await _db.Products.CountAsync(x => x.Data!.Contains(value) && x.Data!.Contains((byte)0) &&
            x.Data!.First() == 0 && x.Data![x.Revision] == 128 && x.Data.ElementAt(1) == 255), Is.EqualTo(1));
        Assert.That(_db.Products.Count(x => x.Data!.Any()), Is.EqualTo(1));
    }

    [Test]
    public async Task ShiftsAndConversionsPreserveClrWidthsAndMidpoints()
    {
        var values = new[] { int.MaxValue, int.MinValue, -1, 0, 1 };
        decimal[] prices = [2.5m, 3.5m, -2.5m, -3.5m, 0.125m];
        _db.AddRange(values.Select((v, i) => new Product { Name = v.ToString(), Revision = v, Price = prices[i] }));
        await _db.SaveChangesAsync();
        var rows = _db.Products.OrderBy(x => x.Id);
        foreach (var count in new[] { -1, 0, 1, 32, 63, 64 })
        {
            Assert.That(await rows.Select(x => x.Revision << count).ToArrayAsync(), Is.EqualTo(values.Select(v => v << count)));
            Assert.That(rows.Select(x => x.Revision >> count).ToArray(), Is.EqualTo(values.Select(v => v >> count)));
            Assert.That(rows.Select(x => (long)x.Revision << count).ToArray(), Is.EqualTo(values.Select(v => (long)v << count)));
        }
        Assert.That(rows.Select(x => Convert.ToInt32(x.Price)).ToArray(), Is.EqualTo(prices.Select(Convert.ToInt32)));
        Assert.That(rows.Count(x => Convert.ToBoolean(x.Price)), Is.EqualTo(5));
    }

    [Test]
    public async Task BoxedConversionsHandleNullsAndRejectInvalidParsing()
    {
        _db.AddRange(new Product { Name = "missing" }, new Product { Name = "value", Group = 3 });
        await _db.SaveChangesAsync();
        var rows = _db.Products;
        Assert.That(await rows.CountAsync(x => Convert.ToBoolean((object?)x.Group)), Is.EqualTo(1));
        Assert.That(rows.Count(x => Convert.ToInt32((object?)x.Group) == 0), Is.EqualTo(1));
        Assert.That(rows.Count(x => Convert.ToString((object?)x.Group) == ""), Is.EqualTo(1));
        Assert.Throws<InvalidOperationException>(() => rows.Where(x => int.Parse(x.Name) == 0).ToQueryString());
        Assert.Throws<InvalidOperationException>(() => rows.Where(x => Convert.ToBoolean(Convert.ToString(x.Id))).ToQueryString());
    }

    [Test]
    public async Task GeneratedValuesAreEvaluatedPerRow()
    {
        _db.AddRange(Enumerable.Range(1, 8).Select(i => new Product { Name = i.ToString() }));
        await _db.SaveChangesAsync();
        var query = _db.Products.Select(x => new { Key = Guid.NewGuid(), Sample = EF.Functions.Random(), Now = DateTimeOffset.UtcNow });
        var sql = query.ToQueryString();
        Assert.That(sql, Does.Contain("randomblob"));
        Assert.That(sql, Does.Contain("strftime"));
        var rows = await query.ToArrayAsync();
        Assert.That(rows.Select(r => r.Key), Is.Unique);
        Assert.That(rows.Select(r => r.Sample).Distinct().Count(), Is.GreaterThan(1));
        foreach (var row in rows)
        {
            Assert.That(row.Key.Version, Is.EqualTo(4));
            Assert.That(row.Key.Variant, Is.InRange(8, 11));
            Assert.That(row.Sample, Is.GreaterThanOrEqualTo(0d).And.LessThan(1d));
            Assert.That(row.Now.Offset, Is.EqualTo(TimeSpan.Zero));
            Assert.That(row.Now.Year, Is.GreaterThan(2000));
        }
    }

    [Test]
    public async Task StringOperationsKeepEmptyFields()
    {
        _db.AddRange(new Product { Name = "" }, new Product { Name = "abcabc" });
        await _db.SaveChangesAsync();
        Assert.That(_db.Products.Count(x => x.Name.Replace('a', 'b') == ""), Is.EqualTo(1));
        Assert.That(_db.Products.Count(x => string.Join("-", new[] { "a", x.Name, null, "b" }) == "a---b"), Is.EqualTo(1));
        Assert.That(_db.Products.Count(x => x.Name.IndexOf("ab", 1) == 3 && x.Name.IndexOf("c", 1) == 2), Is.EqualTo(1));
    }
}
