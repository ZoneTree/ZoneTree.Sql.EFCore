# Provider design

The embedded assembly registers EF Core Relational services. The server assembly supplies the client connection factory, native reader and design-time options method. Compiled queries can share the same model because the current connection selects the driver at execution time. EF Core's built-in shapers, identity resolution, navigation fixup and change tracker run in both modes.

## Reads

1. The query generator emits ZoneTree SQL and captures parameter names, type mappings and nullability.
2. The parameter processor keeps compatible collection parameters intact. String lists use `COALESCE` for missing values when a list contains NULL. The normal EF processor handles nullable columns and converted elements.
3. Each eligible compiled query holds up to two SQL templates. Parameter names, nullability and object-array lengths determine reuse. EF's parameter processor can veto caching for a particular execution. Templates are immutable during execution and contain no bound values.
4. For a flat projection that returns one value, the compiler reuses EF's row projection delegate. The executor opens the relational connection, leases a statement and binds mapped values. It checks for a second result and releases the reader even if projection fails. One reader per connection can be reused for these non-streaming calls. Nested calls get independent readers.
5. The usual EF pipeline handles includes, tracked entities, split queries, buffered results, custom execution strategies, interceptors and command diagnostics. Eligible streaming reads still bind directly to a native statement behind EF's relational reader. A compatibility check limits the optimization to recognized EF Core 10 and 11 query expression shapes.
6. On disposal the lease resets bindings, closes any cursor and returns to its own session. The connection is released after the reader. A context cannot service concurrent operations. Use a separate context for each concurrent operation.

Thread-safety checks remain enabled by default. A scoped concurrency detector keeps a recursion count and uses a unique async-local ownership token for each outer critical section. A terminal query needs one critical section. Streaming queries enter and leave the guard on every step.

The embedded driver pools databases by path. The client driver pools server sessions. An owned private memory store stays open across EF commands and closes on pool reset or disposal.

## Writes and failure handling

EF orders commands by dependency. Adjacent inserts can share one statement when table, column order and read/write roles agree. ZoneTree evaluates `VALUES` in order and appends generated values to the result in that order. EF's result mappings assign one row to each entity. All-default inserts use individual statements. A single statement runs through the native reader when eligible. When insert parameters follow the exact order of the placeholders, the provider binds them by position to avoid sending parameter names. A batch with multiple statements uses the driver's reader API because the server's public native batch method discards result rows.

EF controls transactions across batches. A zero-row update or delete raises `DbUpdateConcurrencyException` before commit. This is separate from a serialization conflict reported by the engine. With retries enabled, an operation can run more than once. Keep external effects out of the replayable unit. EF can buffer reads when using a retrying execution strategy.

Migration history uses the EF history table. Concurrent migrators update a common key in `__EFMigrationsLock` within the migration transaction. Serializable conflict detection can reject one migrator. This mechanism provides no exclusion for SQL that explicitly suppresses transactions. Run such migrations with a single migration worker.
