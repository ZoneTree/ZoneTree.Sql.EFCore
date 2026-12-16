# Measuring query and write performance

Run the Release build from the repository root with the .NET 11 SDK.

```sh
dotnet run -c Release --project benchmarks/ZoneTree.Sql.EFCore.Benchmarks -- 20000 --server
```

The first argument sets the number of point lookups. Omit `--server` to skip the in-process server on TCP loopback. SQLite and the local ZoneTree databases run in memory. The raw mapper comparison requires a local mapper project.

To include an existing server, set `ZONETREE_BENCHMARK_DATABASE` or `POSTGRES_BENCHMARK_DATABASE` to its connection string. **Use an empty, disposable database for every run.** The harness creates tables, inserts rows and leaves them in place.

## Sample results

One Release run on .NET 11.0.0 and EF Core 11.0.1 used 20,000 synchronous compiled queries per configuration. Each query returned the score for one integer primary key with tracking disabled. Every configuration returned the same checksum of 20,020,000.

| Compiled lookup | Median (ns) | p99 (ns) | Client bytes/op |
| --- | ---: | ---: | ---: |
| ZoneTree embedded, driver | 6,258 | 8,328 | 1,920 |
| ZoneTree embedded, native | 5,294 | 8,577 | 1,696 |
| ZoneTree server, driver | 37,209 | 333,032 | 3,318.8 |
| ZoneTree server, native | 30,963 | 140,282 | 3,011.7 |
| SQLite | 6,480 | 10,435 | 2,480 |
| PostgreSQL 18 | 40,231 | 170,599 | 2,168 |

Within each ZoneTree pair, only `UseNativeQueries` changed. Native execution reduced median latency and allocations in both pairs. The embedded p99 was slightly higher. For comparison, a reused embedded native statement outside EF took 422 ns at the median with zero measured allocations. EF still handles query dispatch, materialization and the reader lifecycle.

The harness also measures tracked lookups, `Contains`, ordered ranges and `SaveChanges`. Allocation costs vary with result shape. For example, a 50-row scalar range allocated 22,393 bytes on the native embedded path and 11,912 bytes with SQLite.

| Client-generated keys per SaveChanges | Embedded median (ms) | Loopback median (ms) | Measured calls |
| ---: | ---: | ---: | ---: |
| 1 | 0.027 | 0.090 | 100 |
| 10 | 0.158 | 0.501 | 20 |
| 100 | 1.358 | 3.033 | 3 |
| 1,000 | 14.725 | 29.523 | 3 |

Write timings include clearing the change tracker, adding entities and saving them. The largest batches have too few samples to estimate tail latency.

## Interpreting a run

- Each database starts with 1,050 rows and one open connection. Each workload warms up for up to 2,000 calls. The three additional read workloads use one tenth of the lookup count.
- Times use `Stopwatch`. Allocations use `GC.GetAllocatedBytesForCurrentThread`, which excludes work on other threads and in other processes.
- The run order is fixed. PostgreSQL used a local Unix socket and a separate process. Storage durability, transport and process placement differ between engines.
- Repeat runs with your own schema, storage, concurrency, diagnostics and network conditions before selecting batch sizes or setting latency targets.
