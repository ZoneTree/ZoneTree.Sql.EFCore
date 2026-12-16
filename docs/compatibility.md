# Compatibility and limits

## Storage

| CLR | Default store type | Behavior |
| --- | --- | --- |
| Signed integers, byte, ushort, uint | INTEGER | Stored as a signed 64-bit integer |
| ulong | DECIMAL(20,0) | Converted through decimal |
| decimal | DECIMAL | Configure precision and scale with `HasPrecision` |
| double, float | REAL | Floating point |
| bool | BOOLEAN | Native boolean |
| string, char | TEXT | String methods use engine text semantics |
| byte[] | BLOB | Materialized as a byte array |
| Guid | UUID | Native identifier |
| DateOnly, TimeOnly | DATE, TIME | Native calendar date and time |
| DateTime | TIMESTAMP | Clock ticks, without the .NET Kind |
| TimeSpan | INTEGER | Signed ticks |
| DateTimeOffset | TEXT | Preserves the offset. SQL ordering and equality use the stored text. Normalize to UTC for instant comparisons |
| Owned aggregates with `ToJson()` | JSON | Scalar path reads, whole document writes and single-property updates |

Use `HasColumnType("JSON")` for a string containing validated JSON. Simple property paths and array indexes are supported. Special characters in path components and arbitrary collection traversal have limited support. The provider does not implement every .NET string, date, math or JSON function. String comparisons, case conversion, trimming and character counting follow ZoneTree SQL semantics. Calendar arithmetic on `DateOnly`, `DateTime` and `TimeOnly` uses ZoneTree date functions with millisecond precision and month-end clamping. `TimeOnly.IsBetween` supports ranges crossing midnight. Unsupported predicates fail translation. EF may evaluate parts of the final projection on the client.

## Database administration and migrations

- Provision a server database separately. `EnsureCreated` creates tables in the selected database. `EnsureDeleted` only resets private in-memory stores. Persistent paths, shared stores and server databases require explicit administration.
- Table creation supports primary, unique, check and foreign-key constraints, including cyclic references, plus generated columns. Common migration operations include table and column renames, adding and dropping columns where the engine permits, and creating and dropping indexes. Index renames require the target model.
- Column changes and constraint changes on ordinary tables use a transactional rebuild when a target model is available. The provider creates a replacement, copies data, regenerates computed columns and recreates modeled indexes. Incoming foreign keys, triggers, some mixed operations and tables without a target model require an explicit migration.
- At runtime the provider reads the catalog before a rebuild to detect additional dependencies such as unmanaged triggers, extra columns, unexpected indexes and incoming cascade relationships. **Generated SQL scripts cannot perform the provider's runtime catalog checks.** Review the actual schema before executing a script. Verify check constraints, custom SQL, views and other objects outside the target model. Idempotent migration scripts with procedural conditions are unsupported.
- Reverse engineering maps tables, view columns, composite keys, unique constraints, foreign keys, trigger names, column collations, generated expressions, partial index filters and index sort directions. A stored INTEGER scaffolds as long. Expression indexes, view definitions, trigger bodies and check constraints require manual configuration.
- Named schemas, sequences, stored procedures and SQL expressions requiring APPLY are unsupported. Use ordinary joins or split queries where applicable.
- Compiled queries and generated runtime models can be used. Native AOT publishing of EF applications is unverified. The native statement API does not imply EF Native AOT support.

## Test coverage

The functional suite covers embedded memory, directory and single-file storage, real loopback server sessions, transaction rollback, concurrency tokens, duplicate keys, streaming cancellation, interceptor behavior, generated values, JSON updates, migrations and schema discovery. Selected upstream EF Core suites cover field mapping, converted keys, Conference Planner, Music Store, SQL null semantics, constructor binding, one-to-one includes and concurrency checks enabled and disabled. EF marks its relational-null join-key case as skipped for upstream issue #15743.

Coverage excludes the full EF specification corpus, interrupted commits under process failure, and long-duration production load. Validate application-specific migrations, generated SQL and failure handling against a copy of the intended database.
