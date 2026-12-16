using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NUnit.Framework;

namespace ZoneTree.Sql.EFCore.Tests;

public partial class ProviderTests
{
    private Shop RawContext(bool retries, bool detailed = false, IInterceptor? interceptor = null)
    {
        var builder = new DbContextOptionsBuilder<Shop>(_options);
        if (retries) new ZoneTreeSqlDbContextOptionsBuilder(builder).EnableConflictRetries(2, TimeSpan.Zero);
        if (interceptor != null) builder.AddInterceptors(interceptor);
        return new Shop(builder.EnableDetailedErrors(detailed).Options);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task RawValuesAreCheckedBeforeConversion(bool retries)
    {
        await using var db = RawContext(retries);
        var invalid = db.Database.SqlQueryRaw<int>("SELECT 'abc' AS Value");
        Assert.Throws<InvalidCastException>(() => invalid.ToList());
        Assert.ThrowsAsync<InvalidCastException>(async () => await invalid.SingleAsync());
        Assert.ThrowsAsync<InvalidCastException>(async () => await invalid.Take(2).Skip(0).ToListAsync());
        Assert.Throws<InvalidCastException>(() => invalid.Concat(invalid).ToArray());
        var valid = db.Database.SqlQueryRaw<int?>("SELECT 1 AS Value UNION ALL SELECT NULL");
        Assert.That(await valid.ToArrayAsync(), Is.EqualTo(new int?[] { 1, null }));
        Assert.That(await db.Database.SqlQueryRaw<bool>("SELECT 1 AS Value").SingleAsync(), Is.True);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task NestedRawReadsUseTheProjectedColumn(bool retries)
    {
        await using var db = RawContext(retries);
        db.Products.Add(new Product { Name = "item" });
        await db.SaveChangesAsync();
        var bad = db.Database.SqlQueryRaw<int>("SELECT 'bad' AS Value");
        var joined = from product in db.Products
                     from value in bad
                     select new { product.Name, Value = value };
        Assert.ThrowsAsync<InvalidCastException>(async () => await joined.ToArrayAsync());
        Assert.Throws<InvalidCastException>(() => db.Products.Select(p => bad.First()).ToList());
        Assert.Throws<InvalidCastException>(() => db.Products.Select(p => bad.FirstOrDefault()).ToList());
        var good = db.Database.SqlQueryRaw<int>("SELECT 42 AS Value");
        Assert.That(await db.Products.Select(p => good.First()).SingleAsync(), Is.EqualTo(42));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task RawEntitiesReportReorderedInvalidAndNullColumns(bool retries)
    {
        await using var db = RawContext(retries, detailed: true);
        db.Products.Add(new Product { Name = "item", Active = true, Data = [1, 2] });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var products = db.Products.FromSqlRaw("""
            SELECT Name, Id, Day, Time, Created, Price, Revision, Token, NULL AS Active, Data, "Group" FROM Products
            """);
        var missing = Assert.ThrowsAsync<InvalidOperationException>(async () => await products.ToListAsync());
        Assert.That(missing!.Message, Does.Contain("Product.Active").And.Contain("null").IgnoreCase);
        var swapped = db.Products.FromSqlRaw("""
            SELECT Name, Id, Day, Time, Created, Name AS Price, Revision, Token, Active, Data, "Group" FROM Products
            """);
        var mismatch = Assert.Throws<InvalidOperationException>(() => swapped.AsNoTracking().ToList());
        Assert.That(mismatch!.Message, Does.Contain("Product.Price").And.Contain("String"));
        var result = await db.Products.FromSqlRaw("""
            SELECT Name, Id, Day, Time, Created, Price, Revision, Token, Active, Data, "Group" FROM Products
            """).AsNoTracking().ToListAsync();
        Assert.That(result.Single().Data, Is.EqualTo(new byte[] { 1, 2 }));
    }

    [Test]
    public async Task FloatLiteralsMatchStoredValuesAndParameters()
    {
        var db = _db.Database;
        await db.ExecuteSqlRawAsync("CREATE TABLE Samples (Reading REAL NOT NULL); CREATE INDEX IX_Reading ON Samples(Reading)");
        float value = -1.234f;
        await db.ExecuteSqlAsync($"INSERT INTO Samples VALUES ({value})");
        var readings = db.SqlQueryRaw<float>("SELECT Reading AS Value FROM Samples");
        Assert.That(readings.Single(v => v == -1.234f), Is.EqualTo(value));
        Assert.That(await readings.SingleAsync(v => v == value), Is.EqualTo(value));
        Assert.That(await readings.CountAsync(v => v == -1.234001f), Is.Zero);
    }

    private sealed class FirstReadConflict : DbCommandInterceptor
    {
        public int Attempts { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (++Attempts == 1) throw new ZoneTreeSqlException(ZoneTreeSqlErrorCode.Busy, "write conflict");
            return ValueTask.FromResult(result);
        }
    }

    [Test]
    public async Task RetryingRawReadsDoNotReplayInvalidCasts()
    {
        var counter = new FirstReadConflict();
        await using var db = RawContext(true, interceptor: counter);
        Assert.ThrowsAsync<InvalidCastException>(async () =>
            await db.Database.SqlQueryRaw<int>("SELECT 'invalid' AS Value").SingleAsync());
        Assert.That(counter.Attempts, Is.EqualTo(2));
        Assert.That(await db.Database.SqlQueryRaw<int>("SELECT 42 AS Value").SingleAsync(), Is.EqualTo(42));
        Assert.That(counter.Attempts, Is.EqualTo(3));
    }
}
