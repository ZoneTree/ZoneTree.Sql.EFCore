# Compatibility and limits

## Storage

| CLR | Default store type | Behavior |
| --- | --- | --- |
| Signed integers, byte, ushort, uint | INTEGER | Stored as a signed 64-bit integer |
| ulong | DECIMAL(20,0) | Converted through decimal |
| decimal | DECIMAL | Configure precision and scale with `HasPrecision` |
| double, float | REAL | A stored `float` widens to double precision. SQL literals use the same widened value for comparisons |
| bool | BOOLEAN | Native boolean |
| string, char | TEXT | String methods use engine text semantics |
| byte[] | BLOB | Materialized as a byte array |
| Guid | UUID | Native identifier |
| DateOnly, TimeOnly | DATE, TIME | Native calendar date and time |
| DateTime | TIMESTAMP | Clock ticks, without the .NET Kind |
| TimeSpan | INTEGER | Signed ticks |
| DateTimeOffset | TEXT | LINQ comparisons, value membership and ordering use UTC ticks. Materialization preserves the offset |
| Owned and complex types with `ToJson()` | JSON | Scalar paths, indexed elements, collection predicates and document updates |

LINQ casts the default `DateTimeOffset` text to `TIMESTAMP` for comparisons. This can prevent use of an ordinary text index. Raw SQL, uniqueness constraints, grouping and distinct values still follow stored text semantics. Use a UTC column when database constraints must identify equivalent instants. Custom value converters determine their own representation.

For a constant offset, the translated `DateTimeOffset(DateTime, TimeSpan)` constructor and `ToOffset` check both UTC and local time bounds. An out-of-range conversion produces SQL NULL. This lets a query filter out those rows even when the engine evaluates the conversion first.

Stored primitive lists and arrays use EF’s JSON serialization. Collection predicates use `json_each` with typed values and numeric indexes. An explicit `EF.Parameter(values)` can send a primitive collection as one JSON parameter. Ordinary `Contains` queries on compatible lists retain native `IN` binding. Indexes into primitive collections can reference the outer row. Mapping a nested list through a scalar converter requires a comparer that snapshots the inner lists. LINQ traversal of those converted lists is unsupported.

For binary data, `byte[]` defaults to BLOB and supports `Length`, `SequenceEqual`, `Any()`, `Contains`, `First()`, indexing and `ElementAt(int)`. Searches and indexing work on raw bytes, including zero and values above 127. Guard indexes with a length check. An out-of-range index produces SQL NULL. EF encodes byte array properties inside JSON documents as Base64 strings. Direct member comparisons, projections and lengths use that encoding.

ZoneTree stores `JSON` as text. For a raw string property, `HasColumnType("JSON")` alone does not enforce valid input. Add a `CHECK (json_valid("Payload") = 1)` constraint to validate a column named `Payload`. Mapped JSON reads support quoted property names and computed array indexes. Missing and explicitly null optional members both project as SQL NULL. Incompatible JSON token types can throw when EF materializes a document.

The provider uses ordinary joins for uncorrelated subqueries and for supported `json_each` projections, including filtered `SelectMany` and ordered primitive lists. A filtered collection projection retains the parent when no elements match. Per-parent pagination, distinct collections and some projected set operations still require `APPLY`. For collections stored as related rows, compare keys or use `Any` to test membership. Comparing two navigation collections with `==` does not compare the sequences of elements.

The provider does not implement every .NET string, date, math or JSON function. String comparisons, case conversion, trimming and character counting follow ZoneTree SQL semantics. Month and year shifts clamp to the last valid day. Tick, microsecond and nanosecond components use integer ticks. The translator preserves the seven fractional digits of stored values across supported date and clock additions. Current-time functions have millisecond resolution. Floating-point durations can incur rounding at large magnitudes. `TimeOnly.IsBetween` supports ranges crossing midnight. `Math.Round` and `decimal.Round` support constant precision and the `ToEven` and `AwayFromZero` modes. Unsupported predicates fail translation. EF may evaluate parts of the final projection on the client.

Subtracting two `DateTime` values returns a signed `TimeSpan`. Subtracting two `TimeOnly` values wraps across midnight. Both preserve ticks. LINQ supports signed `TimeSpan` components and totals, `DateOnly.ToDateTime(TimeOnly)`, and conversions between `TimeSpan` and `TimeOnly` for durations within a single day. `DateTimeOffset` supports `UtcNow`, Unix seconds and milliseconds, and construction or `ToOffset` with a constant offset. Predicates requiring the client’s local time zone, including `DateTimeOffset.Now`, `LocalDateTime` and construction from a `DateTime` alone, fail translation.

Numeric casts of text-backed `char` values use the character code. The provider translates parameterless `ToString()` on ordinary integer and character columns using SQL text conversion. Formatting follows the database's rules. Boolean XOR and integer XOR over simple operands such as columns, constants and parameters are supported. More complex integer operands may require a client projection to avoid evaluating an expression twice.

Integer shifts use the CLR count mask and result width for `int` and `long`. Numeric `Convert` methods round fractional values to the nearest even integer at midpoints. Keep values in the target range because SQL casts do not enforce all CLR overflow checks. Numeric `Parse` translations are limited to integer-to-string round trips. Two-argument `Regex.IsMatch` follows the engine’s regular expression rules. SQL projections of `Guid.NewGuid()` use the engine’s random functions to produce version 4 UUIDs. Generate security-sensitive values separately with a cryptographic random source.

## Raw SQL

Use matching result names and store types with `FromSql` and `Database.SqlQuery`. The provider checks typed reads when streaming results and when buffering them for retries. The checks cover direct sources, derived tables, joins, set operations and projected scalar subqueries. A required NULL or an incompatible result type can cause a materialization error. Turn on `EnableDetailedErrors()` to include property information in EF diagnostics.

Validation sees the result after SQL evaluation. For example, use `CAST(Price AS DECIMAL) AS Price` to return an INTEGER price as a decimal. An explicit SQL cast can itself change a value before EF sees it. Parameter `Size` is metadata. Use an explicit SQL expression if a value needs truncation.

## Entity mapping and keys

The provider supports table splitting, entity splitting and the TPH, TPT and TPC inheritance strategies. For TPC, assign unique keys across the entire hierarchy, for example client-generated GUIDs. Independent integer primary keys in each table can collide. ZoneTree has no shared sequence for the hierarchy.

Global filters on the hierarchy root apply to derived sets and included collections. `IgnoreQueryFilters()` affects only the current query. For a many-to-many include that pages the first collection with `Skip` and `Take` and filters the next collection, use `AsSplitQuery()`. EF generates an unsupported `OUTER APPLY` for that shape in a single query.

ZoneTree automatically generates integer keys for a single INTEGER primary key. For an owned collection that uses a generated integer, configure the element key separately from the owner foreign key.

```csharp
modelBuilder.Entity<Order>().OwnsMany(o => o.Lines, lines =>
{
    lines.WithOwner().HasForeignKey("OrderId");
    lines.Property<int>("Id").ValueGeneratedOnAdd();
    lines.HasKey("Id");
});
```

With a composite key such as `(OrderId, LineNumber)`, assign each line number explicitly. When changing to a single key on an existing table, first ensure the values are unique across owners. Keep a CLR key on elements that must survive detaching and reattaching a graph. A detached entity loses its shadow key.

A composite key can combine a database default with a client-generated GUID. `ValueGeneratedOnAdd()` alone does not create an integer sequence within each partition. For an optional composite relationship, a null in any foreign key component leaves the navigation unmatched.

With notification tracking and automatic change detection disabled, mutate a collection that raises change notifications such as `ObservableHashSet<T>`. Replacing it with a plain `List<T>` breaks notification tracking.

## Saving changes

Use explicit concurrency tokens for optimistic concurrency. ZoneTree has no database-generated `rowversion` type. With application-managed version values, assign a new value when updating a row. A conflicting update or delete raises `DbUpdateConcurrencyException`.

`ExecuteUpdate` supports updates that target a single table, including joins through a TPT hierarchy. EF rejects setters that would modify multiple tables. When a table references itself, immediate foreign key checks can reject a bulk delete that reaches a parent before its dependents. Delete dependents first or configure the appropriate referential action for the relationship.

For complex properties mapped with `ToJson()`, `ExecuteUpdate` supports scalar members, nested objects, primitive arrays and indexed primitive elements. Multiple setters for one document share a single `json_set` assignment. Filter on the array length before updating an index. EF rejects bulk changes inside owned JSON entities and inside collections of structural objects. Use tracked changes for these cases.

A multi-row insert is atomic. If it fails, `DbUpdateException.Entries` can include all entries in the failed statement. Use `MaxBatchSize(1)` when the application requires separate insert statements. The provider supports explicit transactions and savepoints. Ambient `TransactionScope` enlistment is unsupported.

With `EnableConflictRetries()`, run an explicit transaction inside `Database.CreateExecutionStrategy().ExecuteAsync(...)`. A retry can execute the entire delegate again. Let the failed transaction roll back before replay. Cancellation, materialization errors and connection loss do not qualify for conflict retries.

## Database administration and migrations

- Provision a server database separately. `EnsureCreated` creates tables in the selected database. `EnsureDeleted` only resets private in-memory stores. Persistent paths, shared stores and server databases require explicit administration.
- Configure `UseSeeding` for `EnsureCreated` and `UseAsyncSeeding` for `EnsureCreatedAsync`. These callbacks can run again on an existing schema. Check for the seed rows before inserting. If the callback throws or observes cancellation, EF rolls back the callback's writes. Tables and `HasData` rows created before that transaction remain. Retry with a fresh context.
- Table creation supports primary, unique, check and foreign-key constraints, including cyclic references, plus generated columns. Common migration operations include table and column renames, adding and dropping columns where the engine permits, and creating and dropping indexes. Index renames require the target model.
- Column and constraint changes use a transactional rebuild when a target model is available. The provider handles incoming foreign keys, including self-references and all five delete actions. It recreates modeled indexes, preserves additional indexes and triggers, and regenerates computed columns. Column renames use the engine's dependency rewriting. The provider checks directly dependent views after the swap.
- EF can pair a table rename with a primary key name change. The provider handles adjacent drop-key, rename-table and add-key operations by renaming first and rebuilding against the new name. Adding a column with a nonconstant SQL default also uses a rebuild. A conversion from text to JSON checks existing documents during the copy. Malformed JSON aborts the transaction. Valid text retains whitespace and numeric formatting. Validation checks syntax only, so verify that the contents also match the CLR model.
- `Database.Migrate()` reads the live catalog. A check, unique key or foreign key on the rebuilt table must be represented by the target model or explicitly dropped by name. An anonymous check must match the generated name and SQL to survive an automatic rebuild. Dropping an anonymous check or changing its expression on the original database requires explicit SQL. Use explicit SQL for cycles of delete actions across tables that require copying, tables with `AUTOINCREMENT` that must be copied, `STRICT` or `WITHOUT ROWID` targets, and ambiguous mixes of data and schema changes. Run rebuilds on a connection without temporary objects. Review custom SQL that depends on column order, including triggers and views using `SELECT *`.
- `dotnet ef migrations script` supports transactional upgrades and downgrades over a known range. Scripts reconstruct the expected schema from migration DDL and check stored SQL for relevant objects. Even formatting changes can fail this check. Earlier migrations that use `CREATE TABLE AS SELECT` require explicit scripts. Use a runner that stops on the first error and rolls back an open transaction. Keep foreign-key enforcement enabled. If the schema has drifted, inspect it and use `Database.Migrate()` or an explicit migration. Idempotent scripts and rebuilds with `--no-transactions` are unsupported.
- Back-to-back table rebuilds can encounter a transient write conflict. For replayable migrations, `EnableConflictRetries()` lets EF retry its migration transaction. A script executed with `ExecuteSqlRaw` does not use this retry strategy.
- ZoneTree has no named schemas. Omit the schema for tables, views, split mappings and the migration history table. The provider rejects schema-qualified migration operations, including foreign key targets, nested constraints and seed data. It treats a dot inside a single identifier as part of the name. Review any SQL supplied directly through `migrationBuilder.Sql()` separately.
- Sequences, stored procedures and SQL expressions requiring APPLY are unsupported. Use ordinary joins or split queries where applicable.
- Compiled queries and generated runtime models can be used. Linux x64 Native AOT smoke tests cover inserts, synchronous and asynchronous precompiled lookups, cancellation, ranges and reader reuse after a cardinality error. Tests run with native queries enabled and disabled on both transports. EF’s AOT support is experimental and emits trimming and dynamic code warnings. Test every query shape in your published application.
- **EF 10.0.16 precompiled cancellation**. The generated `SingleOrDefaultAsync` interceptor accepts a cancellation token but omits the assignment to `QueryContext.CancellationToken`. Pass the token through async enumeration on .NET 10, for example `await query.AsAsyncEnumerable().SingleOrDefaultAsync(token)`. EF 11.0.1 passes the token directly. The [smoke test](../tests/ZoneTree.Sql.EFCore.AotSmoke/Program.cs) checks both forms.

## Reverse engineering

Both providers scaffold tables, views, composite keys, unique constraints and their declared names, primary and foreign key names, column collations including those on generated columns, partial indexes and sort directions. A stored `INTEGER` scaffolds as `long`. Column and table checks become `HasCheckConstraint` calls. Anonymous checks receive names such as `CK_Stock_1`, skipping names already in use.

Expression indexes, indexes with explicit collations or included columns, view definitions and trigger bodies are stored as `ZoneTree:` annotations in the generated context. EF uses these definitions in creation scripts and migrations. An expression index has no corresponding EF property index. Keep the annotations when editing the context. Review their SQL before deployment, especially when importing a schema from another source. If you rename an object or column, update SQL that refers to it.

When scaffolding a subset with `--table`, include every table and view referenced by the selected objects. The provider orders views by their table sources and uses catalog order for other dependencies. Review deployment order for dependencies inside scalar expressions or application-defined functions. A table with duplicate named checks needs distinct constraint names before scaffolding.

## Test coverage

CI runs the selected upstream suites on EF Core 10 and 11. For each version it compares test names, outcomes and counts across embedded and TCP stores with native queries enabled and disabled. A reader check verifies the configured path after EF probes for diagnostics. Command logging and interception can still require the ADO.NET path.

The functional suite covers embedded memory, directory and single-file storage, real loopback server sessions, transaction rollback, concurrency tokens, duplicate keys, streaming cancellation, interceptor behavior, generated values, JSON updates, migrations and schema discovery. Selected upstream EF Core suites cover TPH inheritance, inherited relationships, many-to-many graph changes, complex type tracking, property values, field mapping, converted keys, Conference Planner, Music Store, SQL null semantics, constructor binding, one-to-one includes and concurrency checks enabled and disabled. Upstream skips include relational-null joins, complex type tracking and some grouping and bulk update scenarios.

The [Northwind suites](../tests/ZoneTree.Sql.EFCore.Specifications/NorthwindTests.cs) exercise joins, filters, projections, set operations, grouping, aggregate operators, compiled queries, `ExecuteUpdate` and `ExecuteDelete`. The [navigation suites](../tests/ZoneTree.Sql.EFCore.Specifications/NavigationTests.cs) cover eager loading and complex relationships. Both run synchronously and asynchronously where supplied by EF, against embedded and loopback server stores.

The [tracking suites](../tests/ZoneTree.Sql.EFCore.Specifications/TrackingTests.cs) exercise `Find` and `FindAsync` through a set, a generic context call and a runtime entity type. They cover tracking overrides and no-tracking includes. The [pooling tests](../tests/ZoneTree.Sql.EFCore.Tests/PoolingTests.cs) check identity resolution across queries, transaction rollback and option reset between leases, reader reuse after cancellation or projection failure, and concurrent compiled queries with varying nullable parameters and collection lengths.

The [loading suites](../tests/ZoneTree.Sql.EFCore.Specifications/LoadingTests.cs) cover explicit loading, fields, lazy proxies, many-to-many navigations and retry after a load fails. [Tracked collection tests](../tests/ZoneTree.Sql.EFCore.Tests/QueryTests.cs) verify identity resolution, local modifications and pending inserts.

The [scalar suites](../tests/ZoneTree.Sql.EFCore.Specifications/ScalarTests.cs) cover operators, conversions, binary data, strings, math and temporal members. The [raw SQL suites](../tests/ZoneTree.Sql.EFCore.Specifications/RawSqlTests.cs) exercise entity and unmapped queries, parameter binding, composition and materialization errors. The [relationship suites](../tests/ZoneTree.Sql.EFCore.Specifications/RelationshipQueryTests.cs) cover keyless views, complex types, split includes and many-to-many loading with and without tracking.

The [data type suites](../tests/ZoneTree.Sql.EFCore.Specifications/DataTypeTests.cs) exercise built-in types, provider conversions, custom comparers and converter round trips. The [mapping suites](../tests/ZoneTree.Sql.EFCore.Specifications/MappingTests.cs) cover table sharing, entity splitting, TPT and TPC queries with assigned TPC keys. The [graph suites](../tests/ZoneTree.Sql.EFCore.Specifications/GraphTests.cs) exercise cascades, orphan deletion, alternate keys, owned collections and relationship changes under snapshot and notification tracking.

The [advanced mapping suites](../tests/ZoneTree.Sql.EFCore.Specifications/AdvancedMappingTests.cs) cover optional dependents, owned entities, shared types and split collection queries. EF Core 11 also provides suites combining TPH, TPT and TPC with JSON and table splitting. The TPC fixtures use assigned keys.

The [inheritance suites](../tests/ZoneTree.Sql.EFCore.Specifications/InheritanceIntegrityTests.cs) test global filters across all three strategies. They also cover TPT and TPC relationships and many-to-many includes with and without tracking in single and split queries. Repeating a TPT include checks that the cached plan still returns the correct derived types.

The [key tests](../tests/ZoneTree.Sql.EFCore.Specifications/KeyIntegrityTests.cs) cover nullable relationships, propagation of generated composite keys and rollback on duplicate keys. The [store-generated value tests](../tests/ZoneTree.Sql.EFCore.Specifications/StoreGeneratedTests.cs) check defaults, computed columns, GUID conversions, save behavior and batched `RETURNING` results. The [seeding tests](../tests/ZoneTree.Sql.EFCore.Specifications/SeedingTests.cs) check tracking state, rollback and retry after failure or cancellation.

The [interception suites](../tests/ZoneTree.Sql.EFCore.Specifications/InterceptionTests.cs) exercise connections, commands, query expressions, transactions and `SaveChanges` with and without a diagnostic listener. They also cover materialization with owned JSON collections and context pooling. [Transaction retry tests](../tests/ZoneTree.Sql.EFCore.Tests/TransactionRetryTests.cs) inject a conflict or cancellation at the second write and check the persisted values and transaction events. [Raw SQL read tests](../tests/ZoneTree.Sql.EFCore.Tests/RawSqlReadTests.cs) cover retries, invalid values, nested results and reordered columns.

The [write suites](../tests/ZoneTree.Sql.EFCore.Specifications/WriteTests.cs) cover transactions, optimistic concurrency, generated values, relationship fixup and model-specific updates. The concurrency fixture compares original property values. The transaction fixture uses separate statements to exercise partial success with automatic transactions disabled. A separate test checks rollback and exception entries with normal batching.

The [bulk suites](../tests/ZoneTree.Sql.EFCore.Specifications/BulkWriteTests.cs) cover inheritance with and without query filters, owned properties and complex models. The unfiltered TPH fixture uses `ON DELETE SET NULL` for its optional self-reference. TPC uses assigned keys.

The [association suites](../tests/ZoneTree.Sql.EFCore.Specifications/AssociationTests.cs) cover regular navigations, owned types and complex properties across relational and JSON mappings. They exercise structural equality, nulls, projections, collection queries, set operations and bulk writes. The [JSON error tests](../tests/ZoneTree.Sql.EFCore.Specifications/BadJsonTests.cs) exercise malformed scalars and arrays. [Provider tests](../tests/ZoneTree.Sql.EFCore.Tests/JsonAssociationTests.cs) verify JSON token types, sibling preservation and reader reuse after a materialization error.

The [migration model tests](../tests/ZoneTree.Sql.EFCore.Specifications/MigrationModelTests.cs) compile snapshots, apply model differences and inspect the resulting catalog through the provider’s reverse engineering services. ZoneTree does not preserve table or column comments.

The [migration SQL tests](../tests/ZoneTree.Sql.EFCore.Specifications/MigrationSqlTests.cs) check EF's generated DDL, seed data commands and unsupported operations. The [migration infrastructure tests](../tests/ZoneTree.Sql.EFCore.Specifications/MigrationInfrastructureTests.cs) run EF's seven migrations on fresh stores, execute upgrade and downgrade scripts, and verify that a failed history insert rolls back a column rename before a retry.

The [migration safety tests](../tests/ZoneTree.Sql.EFCore.Tests/MigrationSafetyTests.cs) check schema validation during configuration, model creation, SQL generation and migration. A rejected rename targeting another schema must leave the local table, its rows and the applied migration list intact.

The [JSON suites](../tests/ZoneTree.Sql.EFCore.Specifications/JsonTests.cs) cover document queries, updates to owned and complex collections, and primitive collections. The all-types fixture configures scalar converters and structural snapshot comparers for nested lists. The [split query and filter suites](../tests/ZoneTree.Sql.EFCore.Specifications/SplitAndFilterTests.cs) exercise composite keys, split navigation loads, filter parameters and named filters.

Some cases assert a specific translation failure, including queries that require `APPLY`, comparisons of constructed tuples or anonymous objects, and local lists of composite keys. They also check that EF rejects membership queries inside a list stored by a scalar text converter. The TPT table-sharing suite checks the concurrency error for a dependent missing its required parent row. Such assertions count as passing tests. Provider-specific cases specify deterministic ordering for first-row selection and nested collections where the base assertions rely on implicit order. The EF 10 test for summing floating-point values converted to decimal uses the same five-place precision as EF 11.

[Compliance tests](../tests/ZoneTree.Sql.EFCore.Specifications/ComplianceTests.cs) compare the provider's test classes with EF's upstream specification base classes on each run. They report newly uncovered suites and stale baseline entries. See [updating EF Core](release.md#updating-ef-core) for the inventory and how to maintain it.

Fault tests cover simultaneous migration workers, bounded server pools, connection loss before commit, and child process exit before, during a race with, and after commit for directory and single-file stores. The race accepts either atomic outcome. These tests cover process loss on one host. Power loss, long-duration load and the full EF specification corpus remain outside this coverage. Validate application-specific migrations, generated SQL and failure handling against a copy of the intended database.
