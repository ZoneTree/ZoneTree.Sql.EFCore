using System.Data.Common;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using NUnit.Framework;

namespace ZoneTree.Sql.EFCore.Tests;

internal static partial class ProductLookups
{
    [ZoneTreeLookup<Product>(nameof(Product.Name))]
    internal static partial string Name(DbContext db, int id);

    [ZoneTreeLookup<Product>(nameof(Product.Group))]
    internal static partial int? Group(Shop db, int id);

    [ZoneTreeLookup<Product>(nameof(Product.Price), OrDefault = true)]
    internal static partial decimal Price(Shop db, int id);

    [ZoneTreeLookup<Product>(nameof(Product.Name))]
    internal static partial string WrongKey(Shop db, long id);

    [ZoneTreeLookup<Product>(nameof(Product.Price))]
    internal static partial int WrongResult(Shop db, int id);
}

public partial class ProviderTests
{
    [Test]
    public void GeneratedLookupsEnforceCardinalityAndObserveTransactions()
    {
        Seed();
        Assert.That(ProductLookups.Group(_db, 1), Is.Null);
        Assert.That(ProductLookups.Group(_db, 2), Is.EqualTo(2));
        Assert.That(ProductLookups.Price(_db, 3), Is.EqualTo(3m));
        Assert.That(ProductLookups.Price(_db, 99), Is.Zero);
        Assert.Throws<InvalidOperationException>(() => ProductLookups.Name(_db, 99));
        using (var transaction = _db.Database.BeginTransaction())
        {
            _db.Database.ExecuteSqlRaw("UPDATE Products SET Name = 'temp' WHERE Id = 1");
            Assert.That(ProductLookups.Name(_db, 1), Is.EqualTo("temp"));
            transaction.Rollback();
        }
        Assert.That(ProductLookups.Name(_db, 1), Is.EqualTo("ab1"));
        Assert.That(_db.ChangeTracker.Entries(), Is.Empty);
    }

    [Test]
    public void GeneratedLookupsCheckKeyAndProjectionTypes()
    {
        Assert.Throws<NotSupportedException>(() => ProductLookups.WrongKey(_db, 1));
        Assert.Throws<NotSupportedException>(() => ProductLookups.WrongResult(_db, 1));
    }

    [Test]
    public void GeneratedLookupHonorsCommandInterceptors()
    {
        Seed();
        using var db = new Shop(new DbContextOptionsBuilder<Shop>(_options)
            .AddInterceptors(new RedirectKey()).Options);
        Assert.That(ProductLookups.Name(db, 1), Is.EqualTo("ab4"));
        Assert.That(ProductLookups.Name(_db, 1), Is.EqualTo("ab1"));
    }

    [Test]
    public void GeneratedLookupDoesNotRetainParametersOnPooledContexts()
    {
        Seed();
        var pool = new PooledDbContextFactory<Shop>(_options, poolSize: 1);
        for (var id = 1; id <= 4; id++)
        {
            using var db = pool.CreateDbContext();
            Assert.That(ProductLookups.Name(db, id), Is.EqualTo($"ab{id}"));
        }
    }

    private sealed class RedirectKey : DbCommandInterceptor
    {
        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            command.Parameters[0].Value = 4;
            return result;
        }
    }
}

public class LookupModelTests
{
    [Test]
    public void ParameterEvaluationReadsCurrentFieldsAndPreservesConversions()
    {
        int? id = 5;
        Expression<Func<object?>> captured = () => id;
        var value = ZoneTreePrecompiledQuery.Evaluate(captured, preferInterpretation: true);
        Assert.That(value(), Is.EqualTo(5));
        id = null;
        Assert.That(value(), Is.Null);
        id = 7;
        var converted = ZoneTreePrecompiledQuery.Evaluate(() => (long)(id.Value + 1), preferInterpretation: true);
        Assert.That(converted(), Is.TypeOf<long>().And.EqualTo(8L));
    }

    private sealed class Renamed : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder builder)
            => builder.UseZoneTreeSql("Data Source=:memory:");

        protected override void OnModelCreating(ModelBuilder builder)
        {
            var product = builder.Entity<Product>().ToTable("other products");
            product.Property(x => x.Name).HasColumnName("select");
            product.Property(x => x.Id).HasColumnName("key number");
        }
    }

    private sealed class Filtered : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder builder)
            => builder.UseZoneTreeSql("Data Source=:memory:");

        protected override void OnModelCreating(ModelBuilder builder)
            => builder.Entity<Product>().HasQueryFilter(x => x.Active);
    }

    [Test]
    public void CacheIsScopedToModelAndNeverBypassesQueryFilters()
    {
        using var other = new Renamed();
        other.Database.EnsureCreated();
        other.Add(new Product { Name = "renamed" });
        other.SaveChanges();
        Assert.That(ProductLookups.Name(other, 1), Is.EqualTo("renamed"));
        using var filtered = new Filtered();
        Assert.Throws<NotSupportedException>(() => ProductLookups.Name(filtered, 1));
        Assert.That(ProductLookups.Name(other, 1), Is.EqualTo("renamed"));
    }
}
