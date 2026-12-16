# Measuring query and write performance

Run the Release build from the repository root with the .NET 11 SDK.

```sh
DOTNET_TieredCompilation=0 dotnet run -c Release --project benchmarks/ZoneTree.Sql.EFCore.Benchmarks -- 20000 --server --generated
```

The first argument sets the number of point lookups. Omit `--server` to skip the in-process server on TCP loopback. The optional `--generated` flag adds batches with database-generated keys and verifies that the keys reached the entities. SQLite and the local ZoneTree databases run in memory. The raw mapper comparison requires a local mapper project.

To include an existing server, set `ZONETREE_BENCHMARK_DATABASE` or `POSTGRES_BENCHMARK_DATABASE` to its connection string. **Use an empty, disposable database for every run.** The harness creates tables, inserts rows and leaves them in place.

## Preview 2 compared with preview 1

The comparison used the same benchmark program against the provider at `05ade39` and the updated provider. Both used .NET 11.0.0, EF Core 11.0.1 and the same local drivers. Tiered compilation was disabled in both builds to reduce variation from JIT optimization during the timed loops. Each process measured 20,000 synchronous compiled point lookups and 2,000 calls per additional read workload. Results below are the median of three process medians per version. Run order was old, new, new, old, old, new. All 47 workloads produced matching checksums.

| Workload | Preview 1 median | Preview 2 median | Before (B/op) | After (B/op) |
| --- | ---: | ---: | ---: | ---: |
| Embedded compiled lookup | 1,981 ns | 552 ns | 1,696 | 520 |
| Embedded tracked lookup | 8,563 ns | 7,676 ns | 6,544 | 6,112 |
| Embedded five-key `Contains` | 12,614 ns | 10,476 ns | 9,584 | 8,408 |
| Embedded 50-row range | 7,386 ns | 6,598 ns | 22,398 | 21,518 |
| Loopback compiled lookup | 16,459 ns | 14,679 ns | 3,010 | 1,855 |
| Loopback 50-row range | 29,619 ns | 22,958 ns | 12,422 | 11,542 |
| Embedded 1,000 generated keys | 8.43 ms | 4.99 ms | 17,212,877 | 4,790,981 |
| Loopback 1,000 generated keys | 12.49 ms | 8.95 ms | 5,231,210 | 4,267,506 |
| Embedded 1,000 client keys | 3.70 ms | 3.78 ms | 4,323,112 | 4,175,136 |
| Loopback 1,000 client keys | 8.40 ms | 7.27 ms | 4,087,728 | 3,938,216 |

Embedded compiled lookup p99 fell from 2,773 ns to 1,055 ns. The updated raw native lookup took 115 ns at the median with no measured allocations. The EF lookup still builds a query context, stores parameters and performs concurrency checks. Allocation sampling also showed that storage iterator arrays account for a large part of embedded range allocations.

Each 1,000-row write sample includes change tracking and saving. The generated-key workload ran ten times per process and the client-key workload ran three times. Treat small write differences cautiously. The loopback driver fallback for `Contains` varied substantially, with a median of 30.1 µs before and 54.2 µs after. This path uses `UseNativeQueries(false)`.

A follow-up pair with 100,000 lookups and 10,000 calls to each additional read workload measured the driver fallback at 29.4 µs before and 30.1 µs after. Its p99 increased from 181 to 413 µs. Native compiled lookups measured 1,942 ns before and 575 ns after on embedded storage, and 16,587 ns before and 14,597 ns after on loopback. Server results are sensitive to scheduling and network latency.

## Earlier preview 1 comparison with other databases

This historical run used the default tiered JIT settings, so compare timings within this section only. One Release run on .NET 11.0.0 and EF Core 11.0.1 used 20,000 synchronous compiled queries per configuration. Each query returned the score for one integer primary key with tracking disabled. Every configuration returned the same checksum of 20,020,000.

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
