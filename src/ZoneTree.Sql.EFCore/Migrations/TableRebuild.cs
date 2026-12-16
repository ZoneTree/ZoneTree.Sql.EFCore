using Microsoft.EntityFrameworkCore.Migrations.Operations;
using ZoneTree.Sql.Parsing;

namespace ZoneTree.Sql.EFCore;

internal sealed partial class ZoneTreeMigrationsSqlGenerator
{
    // EF renames the conventional key together with the table. Perform
    // the native rename first so the rebuild reads the right live catalog
    // and uses the new name in the target model. Never cross other operations.
    private static void MoveKeyChangesAfterRename(List<MigrationOperation> operations)
    {
        for (var i = 1; i + 1 < operations.Count; i++)
        {
            if (operations[i] is not RenameTableOperation { NewName: { } name } rename ||
                operations[i - 1] is not DropPrimaryKeyOperation drop || drop.Table != rename.Name ||
                operations[i + 1] is not AddPrimaryKeyOperation add || add.Table != name)
                continue;

            operations[i - 1] = rename;
            if (i + 2 < operations.Count && operations[i + 2] is DropTableOperation next && next.Name == name)
            {
                // A composite migration immediately discards the renamed table.
                operations.RemoveRange(i, 2);
                continue;
            }

            var moved = new DropPrimaryKeyOperation { Table = name, Name = drop.Name, IsDestructiveChange = drop.IsDestructiveChange };
            moved.AddAnnotations(drop.GetAnnotations());
            operations[i] = moved;
        }
    }

    private static bool RequiresRebuild(MigrationOperation op) => op switch
    {
        AddColumnOperation { DefaultValueSql: { } expression } => !IsConstantDefault(expression),
        AlterColumnOperation or AddPrimaryKeyOperation or DropPrimaryKeyOperation or
        AddUniqueConstraintOperation or DropUniqueConstraintOperation or
        AddForeignKeyOperation or DropForeignKeyOperation or
        AddCheckConstraintOperation or DropCheckConstraintOperation => true,
        _ => false
    };

    // ALTER TABLE ADD can store a literal, including a signed literal.
    // Expressions need to be evaluated for each existing row during a copy.
    private static bool IsConstantDefault(string sql)
        => SqlParser.ParseOne($"CREATE TABLE t (c INTEGER DEFAULT ({sql}))") is CreateTableStatement
        {
            Columns: [{ Constraints: [{ Expression: LiteralExpr or UnaryExpr { Operand: LiteralExpr } }] }]
        };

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

    private static bool IsSchemaChange(MigrationOperation op) => op is
        AddColumnOperation or DropColumnOperation or RenameColumnOperation or CreateIndexOperation
            or RenameIndexOperation or DropIndexOperation or RenameTableOperation or CreateTableOperation or DropTableOperation
        || RequiresRebuild(op);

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
            var source = Quote(column.Name);
            destinations.Add(source);
            // JSON shares TEXT storage. Validate conversions during the copy
            // and keep the original spelling, whitespace and numeric precision.
            if (!added && column.StoreType.Equals("JSON", StringComparison.OrdinalIgnoreCase) &&
                changes.OfType<AlterColumnOperation>().Any(c => c.Name == column.Name &&
                    !string.Equals(c.OldColumn.ColumnType, "JSON", StringComparison.OrdinalIgnoreCase)))
                source = $"CASE WHEN json_valid({source}) = 0 THEN json({source}) ELSE {source} END";
            values.Add(added ? literal! : literal == null ? source : $"COALESCE({source}, {literal})");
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
