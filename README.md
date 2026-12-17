![ZoneTree.Sql.EFCore · One DbContext for embedded and server databases](https://raw.githubusercontent.com/ZoneTree/ZoneTree.Sql.EFCore/main/docs/images/banner.svg)

# ZoneTree.Sql.EFCore

[![NuGet embedded](https://img.shields.io/nuget/v/ZoneTree.Sql.EFCore.svg?label=ZoneTree.Sql.EFCore)](https://www.nuget.org/packages/ZoneTree.Sql.EFCore/)
[![NuGet server](https://img.shields.io/nuget/v/ZoneTree.Sql.EFCore.Server.svg?label=ZoneTree.Sql.EFCore.Server)](https://www.nuget.org/packages/ZoneTree.Sql.EFCore.Server/)
[![Build and Test](https://github.com/ZoneTree/ZoneTree.Sql.EFCore/actions/workflows/dotnet.yml/badge.svg)](https://github.com/ZoneTree/ZoneTree.Sql.EFCore/actions/workflows/dotnet.yml)
![License](https://img.shields.io/badge/license-MIT-blue.svg)
![.NET](https://img.shields.io/badge/.NET-10%20%7C%2011-512BD4.svg)
[![Join Discord](https://img.shields.io/badge/Discord-Join-5865F2?logo=discord&logoColor=white)](https://discord.gg/d9aDtzVNNv)

**Use Entity Framework Core with [ZoneTree.Sql](https://github.com/ZoneTree/ZoneTree.Sql) inside your application or connect to [ZoneTree.Sql.Server](https://github.com/ZoneTree/ZoneTree.Sql.Server) over TCP.** Switch between them by changing how you configure your `DbContext`. Keep the same entities, LINQ queries and migrations.

The providers use ZoneTree's native sessions for eligible queries and writes by default. EF Core handles change tracking, relationships, transactions and optimistic concurrency. You can use command interceptors and ADO.NET on either connection.

[Quick start](#quick-start) · [Server connections](#connect-to-a-server) · [Types and LINQ](https://github.com/ZoneTree/ZoneTree.Sql.EFCore/blob/main/docs/compatibility.md) · [Migrations](https://github.com/ZoneTree/ZoneTree.Sql.EFCore/blob/main/docs/migrations.md) · [Performance](https://github.com/ZoneTree/ZoneTree.Sql.EFCore/blob/main/docs/perf.md)

## Choose a package

Match the package major version to your **EF Core** version. Use `10.*` for EF Core 10 and `11.*` for EF Core 11.

| Where the database runs | NuGet package | Configure the context |
| --- | --- | --- |
| In memory, in a directory or in a single file | [ZoneTree.Sql.EFCore](https://www.nuget.org/packages/ZoneTree.Sql.EFCore/) | `UseZoneTreeSql` |
| On a database server | [ZoneTree.Sql.EFCore.Server](https://www.nuget.org/packages/ZoneTree.Sql.EFCore.Server/) | `UseZoneTreeSqlServer` |

The server package includes the embedded provider as a dependency. Install just the server package if your application uses both.

## Quick start

Create a console app with the .NET 11 SDK.

```bash
dotnet new console -n Inventory
cd Inventory
dotnet add package ZoneTree.Sql.EFCore --version "11.*"
```

Replace `Program.cs` with this example. It creates a private in-memory database, saves two products and queries the ones that need restocking.

```csharp
using Microsoft.EntityFrameworkCore;

var options = new DbContextOptionsBuilder<Shop>()
    .UseZoneTreeSql("Data Source=:memory:")
    .Options;

await using var shop = new Shop(options);
await shop.Database.EnsureCreatedAsync();

shop.Products.AddRange(
    new Product { Name = "Keyboard", Units = 12 },
    new Product { Name = "Mouse", Units = 3 });
await shop.SaveChangesAsync();

var lowStock = await shop.Products.AsNoTracking()
    .Where(p => p.Units < 5)
    .OrderBy(p => p.Units)
    .Select(p => new { p.Name, p.Units })
    .ToListAsync();

foreach (var item in lowStock)
    Console.WriteLine($"{item.Name} has {item.Units} left");

public sealed class Shop(DbContextOptions<Shop> options) : DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();
}

public sealed class Product
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int Units { get; set; }
}
```

Run `dotnet run`. The application prints `Mouse has 3 left`.

### Keep the data on disk

Use `Data Source=data/shop` for a directory or `Data Source=shop.ztdb;Single File=True` for a single file. The sample inserts rows on every run. For a database that evolves with your application, start with [migrations](https://github.com/ZoneTree/ZoneTree.Sql.EFCore/blob/main/docs/migrations.md) in place of `EnsureCreatedAsync`.

### Connect to a server

Install `ZoneTree.Sql.EFCore.Server` for your EF Core major. [Create a database on the server](https://github.com/ZoneTree/ZoneTree.Sql.Server/blob/main/docs/ztsqld.md) and set `SHOP_CONNECTION` to its client connection string. Replace the options block in the example.

```csharp
var connectionString = Environment.GetEnvironmentVariable("SHOP_CONNECTION")
    ?? throw new InvalidOperationException("Set SHOP_CONNECTION.");

var options = new DbContextOptionsBuilder<Shop>()
    .UseZoneTreeSqlServer(connectionString)
    .Options;
```

In ASP.NET Core, register the context with the same extension method.

```csharp
builder.Services.AddDbContext<Shop>(options =>
    options.UseZoneTreeSqlServer(builder.Configuration.GetConnectionString("Shop")
        ?? throw new InvalidOperationException("Configure ConnectionStrings:Shop.")));
```

## Query and update data

Use `SaveChangesAsync` for a tracked graph. For a change that applies to many rows, send one SQL update without loading the entities.

```csharp
var restocked = await shop.Products
    .Where(p => p.Units < 5)
    .ExecuteUpdateAsync(setters => setters.SetProperty(p => p.Units, p => p.Units + 10));
```

`ExecuteUpdateAsync` runs immediately. Reload any tracked products before using their quantities again.

## Documentation

- [Connections, native queries and retries](https://github.com/ZoneTree/ZoneTree.Sql.EFCore/blob/main/docs/design.md)
- [Type mappings, JSON, LINQ and provider limits](https://github.com/ZoneTree/ZoneTree.Sql.EFCore/blob/main/docs/compatibility.md)
- [Migrations, seeding and reverse engineering](https://github.com/ZoneTree/ZoneTree.Sql.EFCore/blob/main/docs/migrations.md)
- [Performance and benchmarks](https://github.com/ZoneTree/ZoneTree.Sql.EFCore/blob/main/docs/perf.md)
- [SQL engine](https://zonetree.dev/docs/sql/) · [Server](https://zonetree.dev/docs/server/)
- [Build, test and contribute](https://github.com/ZoneTree/ZoneTree.Sql.EFCore/blob/main/.github/CONTRIBUTING.md) · [MIT license](https://github.com/ZoneTree/ZoneTree.Sql.EFCore/blob/main/LICENSE)
