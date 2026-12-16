using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace ZoneTree.Sql.EFCore;

internal sealed partial class ZoneTreeMigrationsSqlGenerator
{
    private static bool RequiresRebuild(MigrationOperation op) => op is
        AlterColumnOperation or AddPrimaryKeyOperation or DropPrimaryKeyOperation or
        AddUniqueConstraintOperation or DropUniqueConstraintOperation or
        AddForeignKeyOperation or DropForeignKeyOperation or
        AddCheckConstraintOperation or DropCheckConstraintOperation;

    private static string? TableOf(MigrationOperation op) => op switch
    {
        ITableMigrationOperation t => t.Table,
        DropIndexOperation d => d.Table,
        RenameIndexOperation r => r.Table,
        _ => null
    };

    private IReadOnlyList<MigrationCommand> GenerateWithRebuilds(List<MigrationOperation> operations,
        IModel? model, MigrationsSqlGenerationOptions options)
    {
        var tables = operations.Where(RequiresRebuild).Select(op => TableOf(op)!).ToHashSet();
        if (tables.Count == 0) return base.Generate(operations, model, options);
        if (model == null || options.HasFlag(MigrationsSqlGenerationOptions.NoTransactions))
            throw new NotSupportedException("A table rebuild requires a target model and transactional migrations.");

        if (options.HasFlag(MigrationsSqlGenerationOptions.Script) && Script == null)
            throw new NotSupportedException("Generate rebuild scripts through IMigrator with a known migration range.");

        var results = new List<MigrationCommand>();
        var pending = new List<MigrationOperation>();
        var rebuilt = new HashSet<string>();
        foreach (var operation in operations)
        {
            if (TableOf(operation) is not { } name || !tables.Contains(name) || !IsSchemaChange(operation))
            {
                pending.Add(operation);
                continue;
            }

            // Collapse only changes to this table. Never silently move a user
            // SQL statement or data migration across a schema change.
            if (!rebuilt.Add(name)) continue;
            var changes = operations.Where(op => TableOf(op) == name && IsSchemaChange(op)).ToList();
            var first = operations.IndexOf(changes[0]);
            var last = operations.IndexOf(changes[^1]);
            var table = model.GetRelationalModel().FindTable(name, null);
            if (table == null
                || changes.Any(c => c is RenameTableOperation or DropTableOperation or CreateTableOperation)
                || operations.Skip(first).Take(last - first).Any(op => op is SqlOperation or InsertDataOperation
                    or UpdateDataOperation or DeleteDataOperation))
                throw new NotSupportedException($"Table '{name}' requires an explicit migration. Check dependencies and operation order.");

            results.AddRange(base.Generate(pending, model, options));
            pending.Clear();
            // Let the engine rewrite dependent SQL and referencing keys before
            // we capture the catalog. A copy with renamed columns cannot do that.
            var renames = changes.OfType<RenameColumnOperation>().ToList();
            if (renames.Count != 0)
            {
                if (renames.Any(r => changes.OfType<AddColumnOperation>().Any(c => c.Name == r.Name) ||
                    changes.OfType<DropColumnOperation>().Any(c => c.Name == r.NewName)))
                    throw new NotSupportedException($"Split overlapping column changes on '{name}' into separate migrations.");
                results.AddRange(base.Generate(renames, model, options));
                changes.RemoveAll(c => c is RenameColumnOperation);
            }

            var replacement = base.Generate(Rebuild(table, changes), model, options);
            results.Add(new RebuildCommand(Dependencies, table, changes, replacement));
        }
        results.AddRange(base.Generate(pending, model, options));
        return results;
    }

    private static bool IsSchemaChange(MigrationOperation op) => RequiresRebuild(op) ||
        op is AddColumnOperation or DropColumnOperation or RenameColumnOperation or CreateIndexOperation
            or RenameIndexOperation or DropIndexOperation or RenameTableOperation or CreateTableOperation or DropTableOperation;

    private List<MigrationOperation> Rebuild(ITable table, List<MigrationOperation> changes)
    {
        var name = table.Name;
        var temp = "__ef_rebuild_" + name;
        var create = new CreateTableOperation { Name = temp, Comment = table.Comment };
        create.AddAnnotations(table.GetAnnotations());
        if (table.PrimaryKey != null) create.PrimaryKey = AddPrimaryKeyOperation.CreateFrom(table.PrimaryKey);
        create.UniqueConstraints.AddRange(table.UniqueConstraints.Where(k => !k.GetIsPrimaryKey())
            .Select(AddUniqueConstraintOperation.CreateFrom));
        create.CheckConstraints.AddRange(table.CheckConstraints.Select(AddCheckConstraintOperation.CreateFrom));
        create.ForeignKeys.AddRange(table.ForeignKeyConstraints.Select(AddForeignKeyOperation.CreateFrom));

        foreach (var key in create.ForeignKeys)
            if (key.PrincipalTable == name) key.PrincipalTable = temp;

        var destinations = new List<string>();
        var values = new List<string>();
        foreach (var column in table.Columns.OrderBy(c => c.Order ?? int.MaxValue))
        {
            var definition = new AddColumnOperation
            {
                Table = temp, Name = column.Name, ColumnType = column.StoreType, IsNullable = column.IsNullable,
                DefaultValue = column.TryGetDefaultValue(out var value) ? value : null,
                DefaultValueSql = column.DefaultValueSql, ComputedColumnSql = column.ComputedColumnSql,
                IsStored = column.IsStored, Collation = column.Collation, Comment = column.Comment
            };
            definition.AddAnnotations(column.GetAnnotations());
            create.Columns.Add(definition);
            if (column.ComputedColumnSql != null) continue;

            ColumnOperation? fallback = null;
            bool added = false;
            for (int i = changes.Count - 1; i >= 0; --i)
            {
                switch (changes[i])
                {
                    case AddColumnOperation add when add.Name == column.Name:
                        fallback = add;
                        added = true;
                        break;
                    case AlterColumnOperation alter when alter.Name == column.Name && !alter.IsNullable:
                        fallback = alter;
                        break;
                }
                if (added) break;
            }

            // A migration can supply a one-time default even when the target
            // schema has no permanent DEFAULT constraint.
            var literal = fallback?.DefaultValueSql;
            if (literal == null && fallback?.DefaultValue is { } defaultValue)
                literal = Dependencies.TypeMappingSource.GetMappingForValue(defaultValue).GenerateSqlLiteral(defaultValue);
            if (added && literal == null) continue;
            destinations.Add(Quote(column.Name));
            values.Add(added ? literal! : literal == null ? Quote(column.Name) : $"COALESCE({Quote(column.Name)}, {literal})");
        }
        if (values.Count == 0)
            throw new NotSupportedException($"No columns available to copy while rebuilding '{name}'.");

        List<MigrationOperation> result =
        [
            create,
            new SqlOperation { Sql = $"INSERT OR ABORT INTO {Quote(temp)} ({string.Join(", ", destinations)}) " +
                                     $"SELECT {string.Join(", ", values)} FROM {Quote(name)};" },
            new DropTableOperation { Name = name },
            new RenameTableOperation { Name = temp, NewName = name }
        ];
        result.AddRange(table.Indexes.Select(CreateIndexOperation.CreateFrom));
        return result;
    }
}
