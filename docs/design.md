# Provider design

The embedded assembly registers EF Core Relational services. The server assembly supplies the client connection factory, native reader and design-time options method. Compiled queries can share the same model because the current connection selects the driver at execution time. EF Core's built-in shapers, identity resolution, navigation fixup and change tracker run in both modes.

## Reads

1. The query generator emits ZoneTree SQL and captures parameter names, type mappings and nullability.
2. The parameter processor keeps compatible collection parameters intact. String lists use `COALESCE` for missing values when a list contains NULL. The normal EF processor handles nullable columns and converted elements.
3. A rented relational command checks whether the query is eligible for native execution. An interceptor must be able to modify, suppress or replace a command, so the usual EF command pipeline handles intercepted queries.
4. The command opens the relational connection, leases a statement from its existing session, binds provider values and hands EF a typed reader. The lightweight command retained for EF's reader lifecycle holds no parameters. EF's parameter dictionary can still contain boxed values.
5. On disposal the lease resets bindings, closes any cursor and returns to its own session. The connection is released after the reader. A context cannot service concurrent operations. Use a separate context for each concurrent operation.

The embedded driver pools databases by path. The client driver pools server sessions. An owned private memory store stays open across EF commands and closes on pool reset or disposal.

## Writes and failure handling

EF orders commands by dependency. A batch groups adjacent inserts only when all columns are written, no generated values are read, and table and column order agree. Other commands use EF's per-command result mapping. The server can execute parameterized scripts with multiple result sets. Its public native batch method only returns an aggregate affected count, so the write path uses the driver's reader API.

EF controls transactions across batches. A zero-row update or delete raises `DbUpdateConcurrencyException` before commit. This is separate from a serialization conflict reported by the engine. With retries enabled, an operation can run more than once. Keep external effects out of the replayable unit. EF can buffer reads when using a retrying execution strategy.

Migration history uses the EF history table. Concurrent migrators update a common key in `__EFMigrationsLock` within the migration transaction. Serializable conflict detection can reject one migrator. This mechanism provides no exclusion for SQL that explicitly suppresses transactions. Run such migrations with a single migration worker.
