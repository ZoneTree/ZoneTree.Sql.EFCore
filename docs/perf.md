# Measuring query and write performance

## Native AOT and JIT lookup benchmark

The [lookup benchmark](../benchmarks/ZoneTree.Sql.EFCore.LookupBenchmarks) uses one shared query and timing loop. Separate executables let EF generate each provider's model and query independently. All three builds read the integer score for a parameterized primary key with tracking disabled and `Single()` cardinality.

- **Native AOT** runs the EF query generated during publish.
- **JIT with generated EF code** compiles the same generated C# at runtime. ZoneTree's EF interceptor files matched byte for byte between the AOT and JIT builds.
- **JIT with `EF.CompileQuery`** uses the runtime query pipeline from the original benchmark. This control shows the cost of changing the EF execution path.

The `native` flag selects `UseNativeQueries`. Before the change EF generated a standard parameter that failed the [native binding check](../src/ZoneTree.Sql.EFCore/Storage/ZoneTreeCommand.cs). Both settings used ADO.NET for this lookup. The updated provider preserves native bindings and uses the [direct terminal reader](../src/ZoneTree.Sql.EFCore/Query/NativeTerminal.cs) when eligible. The [typed lookup](../README.md#native-aot-and-generated-lookups) takes the key directly. The raw reference reuses a prepared ZoneTree statement outside EF.

### ZoneTree Native AOT results

Measured on December 16, 2026 with .NET 11.0.0, EF Core 11.0.1 and Linux x64 on an Intel Core Ultra 7 265KF. The previous AOT executable and three new builds ran in rotating order, six fresh processes per build. Each workload used 2,000 warmups and 20,000 synchronous lookups, cycling through 1,000 keys in a 1,050-row in-memory database. Each connection stayed open. The server ran in process over TCP loopback. Processes were restricted to CPUs 2–7. JIT tiering was disabled. All 180 workload checksums matched.

Each p50, p99 and allocation figure is the median of six process results. The range shows the smallest and largest process p50. Bytes include allocations on the calling thread only.

| Lookup | p50 (ns) | p99 (ns) | Bytes/op | p50 range (ns) |
| --- | ---: | ---: | ---: | ---: |
| Embedded, previous EF native enabled | 3,085 | 3,606 | 4,048 | 3,037–3,129 |
| Embedded, EF driver | 2,770 | 5,814 | 3,184 | 2,723–2,810 |
| Embedded, EF native | 2,290 | 2,859 | 2,088 | 2,254–2,316 |
| Embedded, typed | 334 | 455 | 0 | 323–336 |
| Embedded, raw | 126 | 223 | 0 | 123–130 |
| Server, previous EF native enabled | 11,142 | 12,962 | 4,201.5 | 11,083–11,327 |
| Server, EF driver | 10,992 | 15,087 | 3,337.2 | 10,867–11,095 |
| Server, EF native | 10,356 | 12,342 | 2,200.6 | 10,162–10,460 |
| Server, typed | 7,963 | 9,345 | 112.3 | 7,757–8,199 |
| Server, raw | 7,622 | 8,797 | 112 | 7,355–7,663 |

With native queries enabled, ordinary LINQ reduced median latency by 26% embedded and 7% over loopback. It still constructs expression trees and a query context per call. Passing the key directly to the typed method took 334 ns embedded with zero measured caller allocations after warmup. The embedded driver-only p99 increased from 4,423 to 5,814 ns even as its median fell from 3,104 to 2,770 ns.

### Runtime controls

| Lookup | Native AOT p50 (ns) | Generated JIT p50 (ns) | Compiled JIT p50 (ns) |
| --- | ---: | ---: | ---: |
| Embedded, EF driver | 2,770 | 2,714 | 1,025 |
| Embedded, EF native | 2,290 | 2,190 | 547 |
| Embedded, typed | 334 | 378 | 391 |
| Embedded, raw | 126 | 114 | 114 |
| Server, EF driver | 10,992 | 11,267 | 9,251 |
| Server, EF native | 10,356 | 10,456 | 8,569 |
| Server, typed | 7,963 | 8,391 | 8,498 |
| Server, raw | 7,622 | 7,915 | 7,990 |

Only the EF driver and EF native rows switch to `EF.CompileQuery` in the last column. The typed and raw rows execute the same code in both JIT builds. The earlier SQLite and PostgreSQL measurements below used a different benchmark run.

### Reproducing the lookup comparison

Run the following Bash commands from the repository root with the .NET 11 SDK, clang and zlib development files. These commands produce a single sample for each current build. Repeat the execution loop with rotated mode order to check spread. For PostgreSQL, set `POSTGRES_BENCHMARK_DATABASE` to a test connection string. This lookup harness creates a session-local temporary table. ZoneTree and SQLite use fresh in-memory databases.

```bash
set -e
project=benchmarks/ZoneTree.Sql.EFCore.LookupBenchmarks
out="$PWD/.tmp/codex/lookups"
providers=(ZoneTree Sqlite)
if [[ -n ${POSTGRES_BENCHMARK_DATABASE:-} ]]; then providers+=(Postgres); fi
for mode in aot jit compiled; do
  export ArtifactsPath="$out/build-$mode"
  options=()
  if [[ $mode == jit ]]; then options=(-p:PublishAot=false); fi
  if [[ $mode == compiled ]]; then options=(-p:LookupMode=Compiled); fi
  for provider in "${providers[@]}"; do
    dotnet publish "$project/$provider" -c Release -r linux-x64 "${options[@]}" -o "$out/$mode/$provider"
  done
done
unset ArtifactsPath
for mode in aot jit compiled; do
  for provider in "${providers[@]}"; do
    exe="$out/$mode/$provider/${provider}Lookup"
    if [[ $mode == aot ]]; then "$exe" 20000
    else DOTNET_TieredCompilation=0 dotnet "$exe.dll" 20000
    fi
  done
done
```

## General benchmark

Run the Release build from the repository root with the .NET 11 SDK.

```sh
DOTNET_TieredCompilation=0 dotnet run -c Release --project benchmarks/ZoneTree.Sql.EFCore.Benchmarks -- 20000 --server --generated
```

The first argument sets the number of point lookups. Omit `--server` to skip the in-process server on TCP loopback. The optional `--generated` flag adds batches with database-generated keys and verifies that the keys reached the entities. SQLite and the local ZoneTree databases run in memory. The raw mapper comparison requires a local mapper project.

To include an existing server, set `ZONETREE_BENCHMARK_DATABASE` or `POSTGRES_BENCHMARK_DATABASE` to its connection string. **Use an empty, disposable database for every run.** The harness creates tables, inserts rows and leaves them in place.

Use `--mixed` to add a generated insert and ten updates per save. Use `--concurrency=N` to run a warmed compiled lookup on each of N dedicated workers with independent contexts and open connections. The optional `--persistent` flag runs this extra workload against a temporary directory store. It leaves the original in-memory workloads unchanged. Set `--server` to include a loopback server backed by a second store. The harness verifies each returned score and removes the temporary databases after closing the connections.

```sh
DOTNET_TieredCompilation=0 dotnet run -c Release --project benchmarks/ZoneTree.Sql.EFCore.Benchmarks -- 10000 --server --generated --persistent --concurrency=4
```

## Preview 3 compared with preview 2

The same benchmark program ran against `a770872` and the updated provider with .NET 11, EF Core 11.0.1 and the same local driver builds. Each process used `20000 --server --mixed` with tiering disabled. The run order was old, new, new, old, old, new. All 41 workload checksums matched across all six processes. Each entry below is the median of three process results. Allocation figures are bytes allocated on the calling thread.

| Workload | Preview 2 p50 | Preview 3 p50 | Before (B/op) | After (B/op) |
| --- | ---: | ---: | ---: | ---: |
| Embedded compiled lookup | 535 ns | 492 ns | 520 | 336 |
| Embedded 50-row range | 6,691 ns | 4,524 ns | 21,518 | 11,838 |
| Embedded mixed save | 74.8 µs | 65.8 µs | 183,069 | 176,645 |
| Loopback compiled lookup | 14.7 µs | 14.4 µs | 1,844 | 1,671 |
| Loopback 50-row range | 23.0 µs | 20.0 µs | 11,543 | 1,880 |
| Loopback mixed save | 202 µs | 193 µs | 68,568 | 67,145 |

The embedded lookup p99 was 978 ns before and 868 ns after. A reused raw statement took 116 ns at p50 and allocated zero bytes in the updated run. The EF caller still creates a query context, supplies parameters and checks ownership. The embedded range still includes storage iterator allocations.

Loopback latency varied by process. The median of the range p99 values increased from 154 to 250 µs. Mixed save p50 values spanned 194–902 µs before and 187–886 µs after. Small latency differences in these workloads are inconclusive.

A separate four-worker run used the persistent command above. Each worker verified 10,000 lookups in a warmed 1,050-row table. Both workloads returned checksum 40,040,000. These measurements reflect a small, cached working set.

| Directory storage | Lookups/s | p50 | p99 |
| --- | ---: | ---: | ---: |
| Embedded | 4,565,220 | 598 ns | 2,997 ns |
| Loopback | 146,375 | 24.6 µs | 82.6 µs |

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
- The general benchmark uses a fixed run order. The preview 1 PostgreSQL run used a local Unix socket and a separate process. Storage durability, transport and process placement differ between engines.
- Repeat runs with your own schema, storage, concurrency, diagnostics and network conditions before selecting batch sizes or setting latency targets.
