# ZoneTree.Sql.EFCore

An Entity Framework Core relational provider for embedded [ZoneTree.Sql](https://github.com/ZoneTree/ZoneTree.Sql) and [ZoneTree.Sql.Server](https://github.com/ZoneTree/ZoneTree.Sql.Server). Both modes use the same model, LINQ translator, type mappings, change tracking and migrations.

| Package | Configuration | Dependency |
| --- | --- | --- |
| `ZoneTree.Sql.EFCore` | `UseZoneTreeSql` | ZoneTree.Sql |
| `ZoneTree.Sql.EFCore.Server` | `UseZoneTreeSqlServer` | Core provider and ZoneTree.Sql.Client |

This is a preview. Match the package major version to EF Core 10 or 11. The native APIs require ZoneTree.Sql and ZoneTree.Sql.Client 1.0.7. Use local source checkouts until those versions are available on your package feed.

## Try it in memory

Reference the embedded project or package and run this console program.

```csharp
using Microsoft.EntityFrameworkCore;

var options = new DbContextOptionsBuilder<Shop>()
    .UseZoneTreeSql("Data Source=:memory:")
    .Options;

await using var shop = new Shop(options);
await shop.Database.EnsureCreatedAsync();

var item = new Product { Name = "Keyboard", Price = 49.90m };
shop.Products.Add(item);
await shop.SaveChangesAsync();

int[] ids = [item.Id];
var prices = await shop.Products.AsNoTracking()
    .Where(p => ids.Contains(p.Id))
    .OrderBy(p => p.Price)
    .Select(p => new { p.Name, p.Price })
    .ToListAsync();

foreach (var price in prices)
    Console.WriteLine($"{price.Name} {price.Price:F2}");

public sealed class Shop(DbContextOptions<Shop> options) : DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();
}

public sealed class Product
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    [Precision(12, 2)] public decimal Price { get; set; }
}
```

For a directory database use `UseZoneTreeSql("Data Source=data/shop")`. For a single file use `UseZoneTreeSql("Data Source=shop.ztdb;Single File=True")`.

For a server, reference the server provider, provision the database on the server and supply its client connection string through configuration.

```csharp
var options = new DbContextOptionsBuilder<Shop>()
    .UseZoneTreeSqlServer(connectionString, o => o.MaxBatchSize(64))
    .Options;
```

Both methods also accept an existing driver connection. The caller retains ownership unless `contextOwnsConnection: true` is specified. Keep an externally supplied in-memory connection open while you need its contents. A private in-memory database created from a connection string lives for one context or one rental from a context pool.

## Execution

Generated LINQ reads use the open connection's native session by default. Statements are leased from that session's cache. EF materializes results through a typed reader. Commands requiring interceptors, command diagnostics, EF buffering or special parameters use the regular driver. Set `o.UseNativeQueries(false)` to use the driver for every query.

For many typed arrays and lists, `ids.Contains(p.Id)` becomes `"Id" IN @ids`. The query text stays the same as the number of items changes. Other collection shapes use EF's normal expansion and null handling.

`SaveChanges` batches up to 64 modifications by default. Compatible inserts with client keys share a multi-row `VALUES` clause. Individual `RETURNING` results carry generated values and concurrency checks. EF controls transaction boundaries and savepoints.

Automatic retries are off by default. For replayable work, `o.EnableConflictRetries()` retries write conflicts, lock timeouts and schema conflicts. With this option, execute a user-managed transaction inside `Database.CreateExecutionStrategy().ExecuteAsync(...)`. A connection failure can leave commit status unknown. The provider never retries that failure automatically.

## Build and test

Use the .NET 11 SDK and C# 15. The default build targets EF Core 11. Pass `-p:EFCoreMajor=10` to build the .NET 10 line. Put the ZoneTree.Sql and ZoneTree.Sql.Server checkouts together in this repository's parent or grandparent directory, or set `-p:ZoneTreeSqlRoot=/path/to/their/parent`. Use `-p:UsePackages=true` to resolve the drivers from NuGet instead.

```sh
dotnet test -c Release
dotnet test -c Release -p:EFCoreMajor=10
ZONETREE_SPEC_SERVER=1 dotnet test tests/ZoneTree.Sql.EFCore.Specifications -c Release
ZONETREE_SPEC_SERVER=1 dotnet test tests/ZoneTree.Sql.EFCore.Specifications -c Release -p:EFCoreMajor=10
dotnet pack src/ZoneTree.Sql.EFCore -c Release
dotnet pack src/ZoneTree.Sql.EFCore.Server -c Release
```

The provider tests start their own loopback server and exercise both execution paths. The selected Microsoft EF specification suites use embedded storage by default. Set `ZONETREE_SPEC_SERVER=1` for their loopback server run.

## Migrations and tools

Add the matching `Microsoft.EntityFrameworkCore.Design` package to your startup project and install a matching `dotnet-ef` tool. Use migrations from the beginning for an evolving database. `EnsureCreated` bypasses migration history.

```sh
dotnet ef migrations add Initial
dotnet ef database update
dotnet ef dbcontext scaffold 'Data Source=data/shop' ZoneTree.Sql.EFCore --no-onconfiguring
```

The server scaffolding provider name is `ZoneTree.Sql.EFCore.Server`. Use a named connection string for credentials. Some schema changes require manual rebuilds. Review the [compatibility notes](docs/compatibility.md), [implementation notes](docs/design.md) and [benchmark guide](docs/perf.md) before deploying.
