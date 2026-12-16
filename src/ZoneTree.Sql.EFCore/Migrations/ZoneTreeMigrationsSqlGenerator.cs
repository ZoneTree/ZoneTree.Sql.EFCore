using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace ZoneTree.Sql.EFCore;

internal sealed partial class ZoneTreeMigrationsSqlGenerator(MigrationsSqlGeneratorDependencies dependencies)
    : MigrationsSqlGenerator(dependencies)
{
    internal RebuildScript? Script { get; set; }

    public override IReadOnlyList<MigrationCommand> Generate(IReadOnlyList<MigrationOperation> operations,
        IModel? model = null, MigrationsSqlGenerationOptions options = MigrationsSqlGenerationOptions.Default)
    {
        // Check the original operations before combining foreign keys or
        // grouping rebuilds by unqualified table name.
        var qualifiedData = false;
        foreach (var operation in operations)
        {
            if (operation is SequenceOperation or RestartSequenceOperation or RenameSequenceOperation or DropSequenceOperation)
                throw new NotSupportedException("ZoneTree.Sql does not support sequences.");
            if (operation is InsertDataOperation or UpdateDataOperation or DeleteDataOperation)
                qualifiedData |= ((ITableMigrationOperation)operation).Schema != null;
            else
                ValidateSchema(operation);
        }

        var rewritten = operations.ToList();
        // Keep cyclic foreign keys inline when both tables are new.
        foreach (var group in operations.OfType<AddForeignKeyOperation>().GroupBy(k => (k.Table, k.Schema)))
        {
            var index = rewritten.FindIndex(o => o is CreateTableOperation t &&
                t.Name == group.Key.Table && t.Schema == group.Key.Schema);
            if (index < 0) continue;

            var original = (CreateTableOperation)rewritten[index];
            var copy = new CreateTableOperation
            {
                Name = original.Name, Schema = original.Schema, Comment = original.Comment,
                PrimaryKey = original.PrimaryKey, IsDestructiveChange = original.IsDestructiveChange
            };
            copy.AddAnnotations(original.GetAnnotations());
            copy.Columns.AddRange(original.Columns);
            copy.CheckConstraints.AddRange(original.CheckConstraints);
            copy.UniqueConstraints.AddRange(original.UniqueConstraints);
            copy.ForeignKeys.AddRange(original.ForeignKeys);
            copy.ForeignKeys.AddRange(group);
            rewritten[index] = copy;
            foreach (var key in group) rewritten.Remove(key);
        }
        MoveKeyChangesAfterRename(rewritten);
        var commands = GenerateWithRebuilds(rewritten, model, options);
        // Preserve EF's validation errors for malformed seed operations.
        // A migration snapshot can supply an implicit schema for seed data.
        if (qualifiedData || model?.GetDefaultSchema() != null)
            throw UnsupportedSchema();

        return options.HasFlag(MigrationsSqlGenerationOptions.Script) && Script != null
            ? Script.Expand(commands) : commands;
    }

    private static NotSupportedException UnsupportedSchema() => new("ZoneTree.Sql has no schemas.");

    private static void ValidateSchema(MigrationOperation operation)
    {
        if (operation is EnsureSchemaOperation or DropSchemaOperation
            or ITableMigrationOperation { Schema: not null }
            or RenameTableOperation { NewSchema: not null }
            or RenameIndexOperation { Schema: not null }
            or DropIndexOperation { Schema: not null }
            or AddForeignKeyOperation { PrincipalSchema: not null }
            or AlterColumnOperation { OldColumn.Schema: not null }
            or AlterTableOperation { OldTable.Schema: not null })
            throw UnsupportedSchema();

        if (operation is CreateTableOperation table)
        {
            if (table.PrimaryKey != null) ValidateSchema(table.PrimaryKey);
            foreach (var column in table.Columns) ValidateSchema(column);
            foreach (var key in table.ForeignKeys) ValidateSchema(key);
            foreach (var key in table.UniqueConstraints) ValidateSchema(key);
            foreach (var check in table.CheckConstraints) ValidateSchema(check);
        }
    }

    private string Quote(string name) => Dependencies.SqlGenerationHelper.DelimitIdentifier(name);

    protected override void Generate(RenameColumnOperation op, IModel? model, MigrationCommandListBuilder builder)
        => builder.Append($"ALTER TABLE {Quote(op.Table)} RENAME COLUMN {Quote(op.Name)} TO {Quote(op.NewName)};")
            .EndCommand();

    protected override void Generate(RenameTableOperation op, IModel? model, MigrationCommandListBuilder builder)
    {
        if (op.NewName != null)
            builder.Append($"ALTER TABLE {Quote(op.Name)} RENAME TO {Quote(op.NewName)};").EndCommand();
    }

    protected override void Generate(RenameIndexOperation op, IModel? model, MigrationCommandListBuilder builder)
    {
        var index = op.Table == null ? null : model?.GetRelationalModel().FindTable(op.Table, op.Schema)?
            .Indexes.SingleOrDefault(i => i.Name == op.NewName);
        if (index == null)
            throw new NotSupportedException("Renaming an index requires its definition in the migration target model.");
        Generate(new DropIndexOperation { Name = op.Name, Table = op.Table }, model, builder);
        Generate(CreateIndexOperation.CreateFrom(index), model, builder);
    }

    protected override void Generate(DropIndexOperation op, IModel? model,
        MigrationCommandListBuilder builder, bool terminate = true)
    {
        builder.Append($"DROP INDEX {Quote(op.Name)}");
        if (terminate) builder.Append(";").EndCommand();
    }

    protected override void ComputedColumnDefinition(string? schema, string table, string name, ColumnOperation op,
        IModel? model, MigrationCommandListBuilder builder)
    {
        builder.Append(Quote(name)).Append(" ").Append(op.ColumnType ?? GetColumnType(schema, table, name, op, model))
            .Append(op.Collation == null ? "" : " COLLATE " + Quote(op.Collation))
            .Append(" GENERATED ALWAYS AS (").Append(op.ComputedColumnSql!).Append(")")
            .Append(op.IsStored == false ? " VIRTUAL" : " STORED");
    }
}
