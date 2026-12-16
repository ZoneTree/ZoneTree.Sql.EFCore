using System.Net;
using Microsoft.EntityFrameworkCore;
using ZoneTree.Sql;
using ZoneTree.Sql.EFCore;
using ZoneTree.Sql.Server;

await Check(new DbContextOptionsBuilder<Shop>().UseZoneTreeSql("Data Source=:memory:").Options);
using var store = ZoneTreeSqlDatabase.OpenInMemory();
var options = new ZoneTreeSqlServerOptions();
options.EndPoints.Add(new IPEndPoint(IPAddress.Loopback, 0));
options.Databases["main"] = store;
await using var server = await ZoneTreeSqlServer.StartAsync(options);
var port = ((IPEndPoint)server.LocalEndPoints[0]).Port;
await Check(new DbContextOptionsBuilder<Shop>().UseZoneTreeSqlServer(
    $"Server=127.0.0.1;Port={port};Database=main;Pooling=false").Options);
Console.WriteLine("Package smoke passed for embedded and server");

static async Task Check(DbContextOptions<Shop> options)
{
    await using var db = new Shop(options);
    await db.Database.EnsureCreatedAsync();
    var items = new[] { new Product { Name = "keyboard" }, new Product { Name = "mouse" } };
    db.AddRange(items);
    await db.SaveChangesAsync();
    foreach (var item in items) item.Name += "!";
    await db.SaveChangesAsync();
    db.ChangeTracker.Clear();
    var id = items[0].Id;
    var name = await db.Products.Where(p => p.Id == id).Select(p => p.Name).SingleAsync();
    if (name != "keyboard!") throw new InvalidOperationException(name);
    if (Lookups.ProductName(db, id) != name) throw new InvalidOperationException("Generated lookup failed.");
}

static partial class Lookups
{
    [ZoneTreeLookup<Product>(nameof(Product.Name))]
    public static partial string ProductName(Shop db, int id);
}

sealed class Shop(DbContextOptions<Shop> options) : DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();
}

sealed class Product
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
}
