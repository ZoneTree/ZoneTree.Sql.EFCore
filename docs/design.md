# Provider design

The embedded assembly registers EF Core Relational services. The server assembly supplies the client connection factory, native reader and design-time options method. Compiled queries can share the same model because the current connection selects the driver at execution time. EF Core's built-in shapers, identity resolution, navigation fixup and change tracker run in both modes.

## Reads

1. The query generator emits ZoneTree SQL and captures parameter names, type mappings and nullability.
2. The parameter processor keeps compatible collection parameters intact. String lists use `COALESCE` for missing values when a list contains NULL. The normal EF processor handles nullable columns and converted elements.
3. Each eligible compiled query holds up to two SQL templates. Parameter names, nullability and object-array lengths determine reuse. EF's parameter processor can veto caching for a particular execution. Templates are immutable during execution and contain no bound values.
4. For a flat projection that returns one value, the compiler reuses EF's row projection delegate. The executor opens the relational connection, leases a statement and binds mapped values. It checks for a second result and releases the reader even if projection fails. Flat synchronous ranges also use the compiled projection. Their cursor acquires the lease on first traversal and releases it on exhaustion, disposal or failure. One private reader per connection can be reused. Nested calls get independent readers.
5. The usual EF pipeline handles includes, tracked entities, split queries, buffered results, custom execution strategies, interceptors and command diagnostics. Eligible streaming reads still bind directly to a native statement behind EF's relational reader. A compatibility check limits the optimization to recognized EF Core 10 and 11 query expression shapes.
6. On disposal the lease resets bindings, closes any cursor and returns to its own session. The connection is released after the reader. A context cannot service concurrent operations. Use a separate context for each concurrent operation.

For `SqlQuery<T>` the relational visitor corrects a scalar projection whose column carries the query root type `IQueryable<T>`. Using the element type avoids an implicit cast that could change invalid text to zero during SQL composition.

The query compiler looks for raw SQL in tables, joins, set operations and projected scalar subqueries. Streaming queries check typed reads inside EF’s nullable branches and detailed error handlers. Retrying queries instead check the reader delegates in EF’s `ReaderColumn` array before those delegates fill the buffer. This preserves ordinal remapping for reordered columns and avoids checking data a second time when reading the buffer. Ordinary model queries incur no extra per-row checks.

The exception detector recognizes `OperationCanceledException`. An interrupted driver operation also counts as cancellation when the caller’s token has been canceled. The same interruption code can indicate a timeout, so the code alone is insufficient.

Thread-safety checks remain enabled by default. The scoped concurrency detector tracks recursion under one lock. Asynchronous operations flow an ownership token. Flat synchronous calls use the current thread until they return, avoiding an execution-context allocation per row. Both paths check existing ownership. A terminal query needs one critical section. Streaming queries enter and leave the guard on every step.

The embedded driver pools databases by path. The client driver pools server sessions. An owned private memory store stays open across EF commands and closes on pool reset or disposal.

### Collection translation

Ordinary list membership can use native `IN` binding. When EF requests one serialized parameter, the provider uses EF's collection mapping and exposes the elements through `json_each`. The engine returns text for keys and values. The provider converts the key to an integer for ordering and casts each value to its mapped type.

An array index can depend on the outer row. ZoneTree cannot resolve that row inside `OFFSET`, so the translator filters on the original ordinal for an unfiltered collection in its natural order. Filtering, sorting or paging can change element positions. Those queries retain EF's normal translation. For set operations, the generator groups the `UNION ALL` rows of a values list inside one operand so that the enclosing operation applies to every row.

## Precompiled queries

EF's precompiler constructs standard relational commands directly. `CommandConstantFactory` recognizes EF's command and input parameter constructors and keeps the original type mapping expressions. The generated C# calls public provider factories once per template. Unknown shapes retain EF's resolver. The terminal reader uses the generated row shaper directly and checks the current connection options, execution strategy and command logging before each read. EF handles buffered, tracked and split queries.

EF also emits a call to `Compile(preferInterpretation: true).Invoke()` to extract captured parameters. The bundled C# generator recognizes those calls in EF-generated ZoneTree interceptor files. For an instance field on a constant closure with an ordinary conversion to `object`, it reads the field at invocation time. Other expressions go to EF's original evaluator. No application source or EF-generated files are edited.

## Writes and failure handling

EF orders commands by dependency. Adjacent inserts can share one statement when table, column order and read/write roles agree. ZoneTree evaluates `VALUES` in order and appends generated values to the result in that order. EF's result mappings assign one row to each entity. All-default inserts use individual statements. A single statement runs through the native reader when eligible. When insert parameters follow the exact order of the placeholders, the provider binds them by position to avoid sending parameter names. The generator records SQL and parameter boundaries while writing each statement. Embedded batches use these offsets to lease individual statements without parsing delimiters in SQL. Remote batches use one native script with named parameters and advance with `NextResultAsync` and `ReadResultAsync`. Both consume statements without result columns and preserve empty `RETURNING` results for EF’s concurrency checks.

EF controls transactions across batches. A zero-row update or delete raises `DbUpdateConcurrencyException` before commit. This is separate from a serialization conflict reported by the engine. With retries enabled, an operation can run more than once. Keep external effects out of the replayable unit. EF can buffer reads when using a retrying execution strategy.

For `ExecuteUpdate` queries with more than two table sources, EF projects the source query into a subquery and joins it to the update target by primary key. This keeps references to the target inside the scope of the original joins. ZoneTree cannot resolve the update target alias in a later `JOIN ... ON` within `UPDATE ... FROM`.

Migration history uses the EF history table. Concurrent migrators update a common key in `__EFMigrationsLock` within the migration transaction. Serializable conflict detection can reject one migrator. This mechanism provides no exclusion for SQL that explicitly suppresses transactions. Run such migrations with a single migration worker.

## Table rebuilds

The migration SQL generator groups compatible column and constraint changes for each table. It emits native column renames first so the engine can update references. The replacement schema comes from the migration target model. A migration command reads the catalog inside EF's transaction, checks for columns and constraints that would disappear, and plans the copy. A self-reference on the replacement points at the replacement itself until it receives the original table name.

Dropping a referenced table can delete or update child rows even when foreign-key checks are deferred. For `NO ACTION`, the provider defers checks during the swap. ZoneTree.Sql 1.0.7 enforces `RESTRICT` immediately. For `RESTRICT`, `CASCADE`, `SET NULL` and `SET DEFAULT`, it copies the affected child tables in dependency order, starting at the leaves. This needs space for the replacement and the affected child rows. The provider restores table definitions and indexes before reinserting rows, restores parents before children, and installs triggers last to avoid firing them during the copy. An error during restoration or validation rolls back the migration. Live migrations check the affected foreign keys before leaving the command.

Script generation uses the same planner. On the first rebuild, the provider reconstructs the starting catalog in a private in-memory database from the earlier migrations and the preceding schema statements. It emits a guard that compares relevant stored definitions and detects extra incoming references before executing the swap. Scripts rely on the engine's foreign-key enforcement at execution and commit. They require the original migration history to reconstruct the schema and cannot infer objects created outside it.

## Reverse engineering

The database model factory combines catalog SQL with column, index and foreign-key metadata. It uses ZoneTree's parser to extract check expressions, including quotes and nested expressions. EF's database metadata has no collection for checks. Temporary annotations carry them to the design-time code generator, which emits standard `ToTable(t => t.HasCheckConstraint(...))` calls. Rebuild validation shares the naming logic so an anonymous check can be recognized on the original database.

For schema objects that need their original SQL, the generated context keeps `ZoneTree:IndexSql:<name>`, `ZoneTree:ViewSql` and `ZoneTree:TriggersSql` on the owning entity. `ZoneTree:ViewOrder` records the order for creating views. A trigger group retains catalog order and can contain multiple statements per trigger. View triggers stay on the view mapping, since EF's `HasTrigger` would also map a table.

The migration model differ delegates relational operations to EF, validates the stored definitions against their owners, and emits `SqlOperation` instances for changes to those objects. It removes dependent objects before table changes, then installs indexes, views and triggers in that order. Replacing a view also reinstalls its triggers. This path is shared by migrations, `EnsureCreated()` and `GenerateCreateScript()`.
