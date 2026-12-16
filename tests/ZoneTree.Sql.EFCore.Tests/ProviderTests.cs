using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using NUnit.Framework;
using ZoneTree.Sql.Client;
using ZoneTree.Sql.Server;

namespace ZoneTree.Sql.EFCore.Tests;

public sealed class Product
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public decimal Price { get; set; }
    public int Revision { get; set; }
    public bool Active { get; set; }
    public Guid Token { get; set; } = Guid.NewGuid();
    public DateOnly Day { get; set; } = new(2025, 6, 8);
    public TimeOnly Time { get; set; } = new(12, 45, 50, 789);
    public DateTime Created { get; set; } = new(2025, 6, 8, 12, 45, 50);
    public byte[]? Data { get; set; }
    public int? Group { get; set; }
    public List<OrderLine> Lines { get; set; } = [];
}

public sealed class OrderLine
{
    public long Id { get; set; }
    public int ProductId { get; set; }
    public Product Product { get; set; } = null!;
    public int Quantity { get; set; }
}

public sealed class Shop(DbContextOptions<Shop> options) : DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();
    public DbSet<OrderLine> Lines => Set<OrderLine>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        var p = builder.Entity<Product>();
        p.Property(x => x.Price).HasPrecision(18, 4);
        p.Property(x => x.Revision).IsConcurrencyToken();
        p.HasIndex(x => x.Name).IsUnique();
    }
}

[TestFixture(false, true)]
[TestFixture(true, true)]
[TestFixture(false, false)]
[TestFixture(true, false)]
public partial class ProviderTests(bool server, bool native)
{
    private ZoneTreeSqlDatabase? _store;
    private ZoneTreeSqlServer? _server;
    private ZoneTreeSqlConnection? _memory;
    private DbContextOptions<Shop> _options = null!;
    private Shop _db = null!;
    private string _connection = null!;

    [SetUp]
    public async Task SetUp()
    {
        var builder = new DbContextOptionsBuilder<Shop>();
        if (server)
        {
            _store = ZoneTreeSqlDatabase.OpenInMemory();
            var options = new ZoneTreeSqlServerOptions();
            options.EndPoints.Add(new IPEndPoint(IPAddress.Loopback, 0));
            options.Databases["main"] = _store;
            _server = await ZoneTreeSqlServer.StartAsync(options);
            var port = ((IPEndPoint)_server.LocalEndPoints[0]).Port;
            _connection = $"Server=127.0.0.1;Port={port};Database=main";
            builder.UseZoneTreeSqlServer(_connection, o => o.UseNativeQueries(native));
        }
        else
        {
            _connection = $"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared";
            _memory = new ZoneTreeSqlConnection(_connection);
            _memory.Open();
            builder.UseZoneTreeSql(_connection, o => o.UseNativeQueries(native));
        }
        _options = builder.Options;
        _db = new Shop(_options);
        Assert.That(await _db.Database.EnsureCreatedAsync(), Is.True);
    }

    [TearDown]
    public async Task TearDown()
    {
        if (_db != null) await _db.DisposeAsync();
        if (_server != null)
        {
            using var connection = new ZoneTreeSqlClientConnection(_connection);
            ZoneTreeSqlClientConnection.ClearPool(connection);
            await _server.DisposeAsync();
        }
        _store?.Dispose();
        _memory?.Dispose();
    }

    [Test]
    public async Task RoundTrip()
    {
        Assert.That(_db.Database.IsZoneTreeSql(), Is.True);
        Assert.That(_db.Database.EnsureCreated(), Is.False);
        var item = new Product { Name = "Jim's €", Price = 123456789.3456m, Active = true, Data = [1, 0, 3] };
        _db.Add(item);
        Assert.That(await _db.SaveChangesAsync(), Is.EqualTo(1));
        Assert.That(item.Id, Is.Positive);
        _db.ChangeTracker.Clear();
        var copy = await _db.Products.SingleAsync(p => p.Id == item.Id);
        Assert.That(copy, Is.EqualTo(item).UsingPropertiesComparer());
        copy.Price += 1;
        _db.SaveChanges();
        Assert.That(_db.Products.AsNoTracking().Single().Price, Is.EqualTo(copy.Price));
        _db.Remove(copy);
        await _db.SaveChangesAsync();
        Assert.That(await _db.Products.AnyAsync(), Is.False);
    }

    [Test]
    public async Task Relationships()
    {
        _db.AddRange(Enumerable.Range(1, 80).Select(i => new Product
        {
            Name = $"p-{i}", Price = i, Lines = [new() { Quantity = i }, new() { Quantity = 1 }]
        }));
        Assert.That(await _db.SaveChangesAsync(), Is.EqualTo(240));
        _db.ChangeTracker.Clear();
        var page = await _db.Products.OrderBy(p => p.Price).Skip(5).Take(4).Include(p => p.Lines)
            .AsSplitQuery().ToListAsync();
        Assert.That(page.SelectMany(p => p.Lines).Sum(l => l.Quantity), Is.EqualTo(34));
        var loaded = _db.Products.Include(p => p.Lines).Single(p => p.Name == "p-5");
        Assert.That(loaded.Lines, Has.Count.EqualTo(2));
        Assert.That(await _db.Lines.Where(l => l.Product.Price > 75m).CountAsync(), Is.EqualTo(10));
    }

    [Test]
    public async Task ConcurrencyFailureRollsBackOtherWrites()
    {
        var a = new Product { Name = "a" };
        var b = new Product { Name = "b" };
        _db.AddRange(a, b);
        _db.SaveChanges();
        await using var winner = new Shop(_options);
        var other = await winner.Products.SingleAsync(x => x.Id == b.Id);
        other.Revision++;
        await winner.SaveChangesAsync();
        a.Price = b.Price = 10;
        var error = Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => _db.SaveChangesAsync());
        Assert.That(error!.Entries.Single().Entity, Is.SameAs(b));
        Assert.That(await winner.Products.AsNoTracking().SumAsync(x => x.Price), Is.Zero);
    }

    [Test]
    public async Task SavepointAndRollback()
    {
        await using var transaction = await _db.Database.BeginTransactionAsync();
        _db.Add(new Product { Name = "a" });
        await _db.SaveChangesAsync();
        await transaction.CreateSavepointAsync("checkpoint");
        _db.Add(new Product { Name = "b" });
        _db.SaveChanges();
        await transaction.RollbackToSavepointAsync("checkpoint");
        Assert.That(await _db.Products.CountAsync(), Is.EqualTo(1));
        await transaction.RollbackAsync();
        Assert.That(_db.Products.Count(), Is.Zero);
    }
}
