# Type mappings and LINQ

The embedded and server providers use the same mappings. ZoneTree enforces column types. Match the shape and types of your SQL results to the EF model, especially when using raw SQL or scaffolding an existing database.

## Storage

| CLR type | Default SQL type | What to consider |
| --- | --- | --- |
| Signed integers, `byte`, `ushort`, `uint` | `INTEGER` | Stored as a signed 64-bit integer |
| `ulong` | `DECIMAL(20,0)` | Converted through decimal |
| `decimal` | `DECIMAL` | Set precision and scale with `HasPrecision` |
| `double`, `float` | `REAL` | A stored `float` widens to double precision |
| `bool` | `BOOLEAN` | Native boolean |
| `string`, `char` | `TEXT` | SQL comparisons use the column's collation |
| `byte[]` | `BLOB` | Preserves the original bytes |
| `Guid` | `UUID` | Native identifier |
| `DateOnly`, `TimeOnly` | `DATE`, `TIME` | Calendar date or clock time |
| `DateTime` | `TIMESTAMP` | Preserves ticks and discards `Kind` |
| `TimeSpan` | `INTEGER` | Signed ticks |
| `DateTimeOffset` | `TEXT` | Preserves the original offset |
| Owned or complex properties mapped with `ToJson()` | `JSON` | Stored as a JSON document |

### Dates and durations

LINQ comparisons, ordering and value membership for `DateTimeOffset` use the UTC instant. The provider casts the stored text to `TIMESTAMP`, which can prevent use of a plain text index. Raw SQL, uniqueness, grouping and `Distinct` follow the stored representation. If a database constraint must identify equivalent instants, use a UTC column.

The `DateTimeOffset(DateTime, TimeSpan)` constructor and `ToOffset` translate for constant offsets. Both UTC and local time must fit the .NET range. An out-of-range conversion produces SQL NULL. Use `UtcNow` or pass an application-computed value for predicates that depend on the client's time zone.

Stored values retain seven fractional digits through supported tick arithmetic. Current-time functions have millisecond resolution. Month and year shifts clamp to the last valid day. Subtracting two `DateTime` values gives a signed duration. Subtracting two `TimeOnly` values wraps at midnight, and `TimeOnly.IsBetween` supports overnight ranges.

## Entity mapping and keys

A single `INTEGER` primary key can generate its own values. For a composite key such as `(OrderId, LineNumber)`, assign the line number explicitly. `ValueGeneratedOnAdd()` does not create a sequence per order. A composite key can combine a database default with a client-generated GUID.

For a generated identifier on an owned collection, give each element its own key.

```csharp
modelBuilder.Entity<Order>().OwnsMany(o => o.Lines, lines =>
{
    lines.WithOwner().HasForeignKey("OrderId");
    lines.Property<int>("Id").ValueGeneratedOnAdd();
    lines.HasKey("Id");
});
```

Check uniqueness across all owners before changing an existing composite key to a single key. Map the key to a CLR property if an element must retain its identity after detaching. A null in any component of an optional composite foreign key leaves the navigation unmatched.

Table splitting, entity splitting and TPH, TPT and TPC inheritance are supported. With TPC, allocate unique keys across the hierarchy, for example client-generated GUIDs. Independent integer keys can collide across tables. Global filters on the root apply to derived types and included collections. `IgnoreQueryFilters()` affects just the current query.

## Collections and joins

For a compatible typed array or list, `ids.Contains(p.Id)` can bind one native `IN` parameter. The SQL stays the same as the number of values changes. EF's normal expansion and null handling apply to other shapes.

Stored primitive lists and arrays use EF's JSON serialization. Collection predicates use `json_each` and typed element values. Array indexes can reference the outer row. If a custom converter serializes a nested collection into one scalar, configure a comparer that snapshots the inner lists. LINQ cannot traverse that scalar as a collection.

Use `Any` or compare keys to test membership in a navigation collection. For a many-to-many include that pages the first collection and filters a nested one, use `AsSplitQuery()`. Some correlated projections, per-parent pagination and set operations require `APPLY`, which ZoneTree does not support.

## JSON documents

Map a structured property with `ToJson()` to query its members. A missing path and an explicit JSON null both project as SQL NULL for optional members. An incompatible JSON value can fail during materialization.

With a complex property mapped to JSON, `ExecuteUpdateAsync` can change several paths in one call. The other members of the document stay intact.

```csharp
await db.Records.Where(r => r.Id == id)
    .ExecuteUpdateAsync(setters => setters
        .SetProperty(r => r.Data.Count, r => r.Data.Count + 1)
        .SetProperty(r => r.Data.Active, true));
```

Check the array length before assigning an indexed primitive element. Use tracked changes and `SaveChanges` for owned JSON entities and collections of structural objects.

For a JSON string column, use `EF.Functions` in a translated query. Paths can be parameters.

```csharp
var path = "$.items[0].sku";
var matches = await db.Documents
    .Where(d => EF.Functions.JsonArrayLength(d.Payload, "$.items") > 0
        && EF.Functions.JsonExtract(d.Payload, path) == sku)
    .ToListAsync();
```

`JsonExtract` returns text or a JSON fragment. `JsonType`, `JsonValid` and `JsonPatch` are also available. A `JSON` column stores text. To enforce valid input for a raw string property, add a constraint such as `CHECK (json_valid("Payload") = 1)`.

## Binary, text and numeric expressions

- A `byte[]` mapped to `BLOB` supports `Length`, `SequenceEqual`, `Any`, `Contains`, `First`, indexing and `ElementAt`. An out-of-range index produces SQL NULL. EF serializes byte arrays in JSON as Base64 strings.
- Case conversion, trimming, character counts and two-argument `Regex.IsMatch` follow the SQL engine's rules. Numeric casts of `char` use the character code.
- `Math.Round` and `decimal.Round` support constant precision with `ToEven` and `AwayFromZero`. Integer shifts respect CLR widths. Numeric `Convert` methods round midpoint values to even. SQL casts can differ from CLR overflow checks.
- Comparisons and predicates must translate to SQL. For a .NET method that has no translation, filter and project the needed columns first, then apply the method in application code.

## Raw SQL

Use matching names and store types with `FromSql` and `Database.SqlQuery<T>`. For example, return `CAST(Price AS DECIMAL) AS Price` when a SQL expression produces an integer and the destination is decimal. Typed reads validate the result after SQL evaluation, including buffered reads during retries. A required NULL or incompatible type can fail materialization. `EnableDetailedErrors()` adds property information to EF diagnostics.

Parameter `Size` is metadata. Use an explicit expression to truncate a value. ZoneTree supports one database namespace. Named schemas, sequences and stored procedures are unsupported.

[Connections and writes](design.md) · [Migrations and reverse engineering](migrations.md) · [SQL engine compatibility](https://github.com/ZoneTree/ZoneTree.Sql/blob/main/docs/compatibility.md)
