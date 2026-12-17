# Performance

A primary-key lookup, a streaming report and a batch of inserts spend time in different parts of the stack. Start with the query shape and connection type your application uses. Measure latency and allocations together.

## Compiled lookups

For a frequently repeated query, compile the LINQ expression once and pass the changing values as parameters. Project only the columns you need.

```csharp
static readonly Func<Shop, int, int> UnitsInStock =
    EF.CompileQuery((Shop shop, int id) => shop.Products
        .AsNoTracking()
        .Where(p => p.Id == id)
        .Select(p => p.Units)
        .Single());
```

Call `UnitsInStock(shop, id)` with a context that uses the same model. The delegate can be shared across requests. Each concurrent request needs its own context. `Single()` checks that exactly one row exists.

### Reference measurements

The [lookup benchmark](../benchmarks/ZoneTree.Sql.EFCore.LookupBenchmarks) reads one integer by primary key on an open connection. The EF rows use the same compiled query. The raw comparison reuses a prepared native SQL statement.

| Execution path | Embedded p50 | Server p50 |
| --- | ---: | ---: |
| EF Core with native queries | 547 ns | 8_569 ns |
| EF Core with ADO.NET | 1_025 ns | 9_251 ns |
| Prepared native SQL | 114 ns | 7_990 ns |

These are medians of six process results on Linux x64, an Intel Core Ultra 7 265KF, .NET 11 and EF Core 11.0.1. Each process warmed up with 2_000 lookups and measured 20_000 synchronous calls cycling through 1_000 keys in a 1_050-row in-memory database. Tiered compilation was disabled. The server ran in the same process over TCP loopback.

EF handles parameter extraction, a query context, result shaping and reader lifetime. A prepared statement lets application code handle those directly. The extra cost is easier to see in-process. Over TCP, reducing the number of round trips can matter more than the choice of reader.

## Reads and writes

| Workload | What to try | What to check |
| --- | --- | --- |
| Read-only lists | Project to a DTO and use `AsNoTracking()` | Returned columns, rows and bytes allocated per call |
| Large result sets | Iterate with `AsAsyncEnumerable()` | Peak memory and how long the connection stays occupied |
| Related collections | Compare `AsSingleQuery()` and `AsSplitQuery()` | Duplicated parent data versus additional round trips |
| Multiple keys | Use `ids.Contains(p.Id)` | Whether the projection and element type allow one native list parameter |
| Inserts | Add several entities before one `SaveChangesAsync()` | Batch size, transaction cost and generated keys |
| Uniform updates | Use `ExecuteUpdateAsync` | Rows affected and any tracked instances that need reloading |

The default batch limit is 64 modifications. Tune it with `MaxBatchSize` using your actual row widths and network latency. Command logging, interceptors and retry strategies can change the execution path. See [native execution](design.md#native-execution).

## Run the benchmarks

Run the [general benchmark](../benchmarks/ZoneTree.Sql.EFCore.Benchmarks) from the repository root with the .NET 11 SDK.

```bash
DOTNET_TieredCompilation=0 dotnet run -c Release --project benchmarks/ZoneTree.Sql.EFCore.Benchmarks -- 20000 --server --generated --mixed
```

The first argument sets the number of point lookups. The harness also measures tracked queries, five-key membership, ordered ranges and writes. It reports p50, p99, calling-thread allocations and a checksum. Compare checksums before comparing times.

| Option | Workload |
| --- | --- |
| `--server` | Add a ZoneTree server on loopback |
| `--generated` | Insert batches and verify the returned keys |
| `--mixed` | Save ten updates and one insert together |
| `--concurrency=4` | Run four workers with independent contexts and connections |
| `--persistent` | Use directory storage for the concurrent lookup workload |

Set `ZONETREE_BENCHMARK_DATABASE` or `POSTGRES_BENCHMARK_DATABASE` to include an external database. **Use an empty, disposable database.** The general benchmark creates tables and leaves data behind.

For the focused lookup comparison on Linux x64, publish the compiled-query variant and run its assembly.

```bash
dotnet publish benchmarks/ZoneTree.Sql.EFCore.LookupBenchmarks/ZoneTree \
  -c Release -r linux-x64 -p:LookupMode=Compiled -o artifacts/lookup
DOTNET_TieredCompilation=0 dotnet artifacts/lookup/ZoneTreeLookup.dll 20000
```

The `Sqlite` and `Postgres` projects share the same workload. Keep runtime settings, database placement and durability consistent. Repeat runs in separate processes, vary run order and inspect p99 latency. Calling-thread allocations exclude work on other threads and in other processes.
