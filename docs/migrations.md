# Migrations and reverse engineering

Choose how to initialize your database before creating tables. Both providers use the same migration operations. Provision a server database separately before connecting.

| Starting point | Approach |
| --- | --- |
| A disposable test database | `EnsureCreatedAsync()` creates tables directly and skips migration history |
| An application with an evolving model | Start with an initial migration and apply later migrations in order |
| An existing SQL database | [Scaffold the model](#reverse-engineering) and review it against the catalog |

Avoid mixing `EnsureCreated` with migrations on the same database. `EnsureDeleted` can reset a private in-memory store. Manage persistent, shared and server databases through their normal administration tools.

## Create and apply migrations

Use the same major version for `dotnet-ef`, `Microsoft.EntityFrameworkCore.Design` and your provider. For example, in an EF Core 11 application with a context registered through `AddDbContext`, run the following from the startup project.

```bash
dotnet add package Microsoft.EntityFrameworkCore.Design --version "11.*"
dotnet tool install --global dotnet-ef --version "11.*"
dotnet ef migrations add Initial
dotnet ef database update
```

If the tools cannot create your context, provide an `IDesignTimeDbContextFactory<TContext>` that uses the same provider and model configuration as the application.

For application-managed deployment, `await context.Database.MigrateAsync()` applies pending migrations against the live catalog. Concurrent migrators coordinate through a row in `__EFMigrationsLock`. Run operations that suppress transactions with a single migration worker.

## Schema changes

| Change | How it runs |
| --- | --- |
| Create a table, rename a table or column, create or drop an index | Direct DDL |
| Add or drop a column | Direct DDL where supported. A nonconstant SQL default can require a rebuild. |
| Change column type, nullability, keys or constraints | Transactional table rebuild using the target model |
| Rename an index | Recreate it from the target model |

A rebuild creates the replacement table, copies data, regenerates computed columns and restores indexes and triggers. The provider checks incoming foreign keys and directly dependent views. Some referential actions require copying child tables as well. Allow space for both the replacement and the affected child rows.

Before deploying a rebuild, review the following points.

- Include every check, unique constraint and foreign key in the target model or explicitly drop it by name. An anonymous check must match the generated name and expression. Changing or removing one on the original database can require explicit SQL.
- Keep foreign-key enforcement enabled and use a connection without temporary objects. Review views and triggers that rely on column order, including `SELECT *`.
- Use explicit SQL for cyclic delete actions that require copying multiple tables, copied tables with `AUTOINCREMENT`, `STRICT` or `WITHOUT ROWID` targets, and ambiguous combinations of schema changes and data operations.
- A conversion from text to JSON checks document syntax during the copy. Invalid JSON aborts the transaction. Check separately that the contents fit your CLR model.

## Deployment scripts

Generate a script for a known range, including the starting migration already installed at the destination.

```bash
dotnet ef migrations script Initial AddInventory --output inventory.sql
```

Use the reverse range for a downgrade. Run the script with a tool that stops on the first error and rolls back an open transaction.

For a rebuild, the provider reconstructs the expected schema from the migration history. It checks stored definitions and incoming references before replacing a table. Even formatting changes can make these checks fail. Inspect schema drift before using a live migration or writing an explicit script.

Idempotent scripts and rebuilds with `--no-transactions` are unsupported. Use explicit scripts if earlier migrations rely on `CREATE TABLE AS SELECT`.

## Seeding

Use `HasData` for model-managed rows. Configure `UseSeeding` for synchronous initialization and `UseAsyncSeeding` for asynchronous initialization. Implement both when an application and the EF tools use different paths.

A callback can run on an existing schema. Check for the seed rows before inserting them. If a callback fails or observes cancellation during `EnsureCreated`, EF rolls back that callback's writes. Tables and `HasData` rows created earlier can remain. Retry with a fresh context.

## Reverse engineering

Install the provider for the target database and the EF design tools, then run one of these commands. `--no-onconfiguring` keeps the connection string out of generated code.

```bash
dotnet ef dbcontext scaffold 'Data Source=data/shop' ZoneTree.Sql.EFCore --no-onconfiguring
```

```bash
dotnet ef dbcontext scaffold "$SHOP_CONNECTION" ZoneTree.Sql.EFCore.Server --no-onconfiguring
```

Review the generated model before applying migrations to an existing database. Scaffolding reads the schema. It does not create migration history for the existing objects.

- A stored `INTEGER` maps to `long`. The provider reads composite keys, named constraints, collations, generated columns, partial indexes, sort directions and views.
- Column and table checks become `HasCheckConstraint` calls. Anonymous checks receive distinct names. Resolve duplicate declared names before scaffolding.
- Expression indexes, indexes with explicit collations or included columns, view SQL and triggers use `ZoneTree:` annotations. Preserve these annotations so creation scripts and migrations retain the original definitions. Update their SQL when renaming referenced objects.
- When selecting a subset with `--table`, include referenced tables and views. Check deployment order for dependencies inside scalar expressions or application-defined functions.

[Type mappings](compatibility.md) · [Transactions and retries](design.md#conflicts-and-retries)
