# Connections, queries and writes

Both providers use the same EF Core model, query translator and change tracker. The connection determines where the SQL executes. Configure one provider per context instance.

## Choose a connection

| Storage | Configuration | Lifetime |
| --- | --- | --- |
| Private memory | `UseZoneTreeSql("Data Source=:memory:")` | One context, or one lease from a context pool |
| Shared memory | `UseZoneTreeSql("Data Source=shop;Mode=Memory;Cache=Shared")` | Keep a connection open while the store is in use |
| Directory | `UseZoneTreeSql("Data Source=data/shop")` | Persistent directory |
| Single file | `UseZoneTreeSql("Data Source=shop.ztdb;Single File=True")` | Persistent file |
| Server | `UseZoneTreeSqlServer(connectionString)` | A database provisioned on the server |

A server connection string identifies the host and database, for example `Server=127.0.0.1;Database=shop;User=app`. Supply credentials and transport settings through your application's configuration. See the [server guide](https://github.com/ZoneTree/ZoneTree.Sql.Server/blob/main/docs/server-guide.md).

You can also pass an open `ZoneTreeSqlConnection` or `ZoneTreeSqlClientConnection`. By default, the caller owns the connection. Set `contextOwnsConnection: true` to transfer ownership to the context.

For example, two short-lived contexts can share a private in-memory database by using the same open connection in sequence.

```csharp
await using var connection = new ZoneTree.Sql.ZoneTreeSqlConnection("Data Source=:memory:");
await connection.OpenAsync();

var options = new DbContextOptionsBuilder<Shop>()
    .UseZoneTreeSql(connection)
    .Options;

await using (var writer = new Shop(options))
{
    await writer.Database.EnsureCreatedAsync();
    writer.Products.Add(new Product { Name = "Mouse", Units = 3 });
    await writer.SaveChangesAsync();
}

await using var reader = new Shop(options);
var count = await reader.Products.CountAsync();
```

Driver pools reuse database handles or server sessions. An EF context pool reuses context instances. For concurrent work, use separate contexts and connections. Finish or dispose each streaming query before releasing its context.

## Native execution

The provider translates LINQ to parameterized SQL. For eligible operations it leases a prepared statement from the current session, binds values and reads the result directly. EF still materializes the projection and applies tracking and identity resolution.

- Queries that use `First`, `Single` or their default-returning variants can use a direct reader for scalar and flat DTO projections. `Single` still checks for a second row.
- A synchronous range can stream rows through the compiled projection. Finishing enumeration, disposing the enumerator or encountering an error releases the statement.
- An interceptor, command logging, buffering or a special parameter can require a `DbCommand`. The provider chooses this path automatically.

Use the same options callback with either provider. To force the ADO.NET path for comparison or diagnostics, turn off native execution.

```csharp
var options = new DbContextOptionsBuilder<Shop>()
    .UseZoneTreeSql("Data Source=data/shop", sql => sql.UseNativeQueries(false))
    .Options;
```

Use `ToQueryString()` to inspect translated SQL. For timing, use the same logging and interception settings as the application you are measuring.

## Saving changes

EF orders writes by dependency and batches up to 64 modifications by default. Adjacent inserts with matching columns can share a multi-row `VALUES` statement. `RETURNING` supplies generated keys, defaults and computed values in input order. EF propagates principal keys to dependents.

A multi-row insert is atomic. If it fails, `DbUpdateException.Entries` can include every entry in the statement. Set `sql.MaxBatchSize(1)` when you need one statement per change. EF controls transactions and savepoints across batches.

`ExecuteUpdate` and `ExecuteDelete` bypass the change tracker. They take effect immediately. Enclose related calls in an explicit transaction and reload affected tracked entities. A single update must target one table, even when its query joins several tables.

## Conflicts and retries

| Situation | How to handle it |
| --- | --- |
| A row changed or disappeared since EF read it | Handle `DbUpdateConcurrencyException`. Reload the row and decide whether to merge or discard changes. |
| A write conflict, lock timeout or schema conflict interrupted an operation | Opt in to `EnableConflictRetries()` for replayable work. |
| The connection dropped during commit | Check the outcome using a stable operation ID before repeating the write. The provider leaves this decision to the application. |

Configure an application-managed concurrency token with `IsConcurrencyToken()` and assign a new value when updating the row. ZoneTree has no automatically generated `rowversion` type.

Automatic retries are off by default. When enabled, the default limit is three retries with a maximum delay of two seconds. Run an explicit transaction inside the execution strategy so EF can repeat the entire unit of work. Use a fresh context for each attempt.

```csharp
var options = new DbContextOptionsBuilder<Shop>()
    .UseZoneTreeSql("Data Source=data/shop", sql => sql.EnableConflictRetries())
    .Options;

await using var coordinator = new Shop(options);
var strategy = coordinator.Database.CreateExecutionStrategy();

await strategy.ExecuteAsync(async () =>
{
    await using var shop = new Shop(options);
    await using var transaction = await shop.Database.BeginTransactionAsync();

    await shop.Products.Where(p => p.Units < 5)
        .ExecuteUpdateAsync(setters => setters.SetProperty(p => p.Units, 10));

    await transaction.CommitAsync();
});
```

Keep external effects such as sending receipts outside the retry delegate. Retrying strategies can buffer query results. Cancellation and connection loss do not trigger automatic retries. Use explicit EF transactions for multi-step writes. Ambient `TransactionScope` enlistment is unsupported.

## Compiled queries and Native AOT

Use [compiled queries](perf.md#compiled-lookups) for frequently repeated query shapes. The provider packages also contain a generator that reads captured parameter values in eligible EF precompiled queries. It falls back to EF's evaluator for other expressions.

Native AOT support in EF Core is experimental. The [example project](../tests/ZoneTree.Sql.EFCore.AotSmoke) shows the EF Tasks, Design and interceptor settings. Exercise your application's actual queries in the published binary, including cancellation and error paths.

For EF Core 10.0.16, the generated `SingleOrDefaultAsync` interceptor can omit the cancellation token. Pass it through asynchronous enumeration with `query.AsAsyncEnumerable().SingleOrDefaultAsync(token)`. EF Core 11.0.1 forwards the token directly.

[Type mappings and LINQ](compatibility.md) · [Migrations and scaffolding](migrations.md) · [Performance](perf.md)
