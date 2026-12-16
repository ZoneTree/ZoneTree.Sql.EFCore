using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace ZoneTree.Sql.EFCore;

internal sealed class ZoneTreeMigrationsSqlGenerator(MigrationsSqlGeneratorDependencies dependencies)
    : MigrationsSqlGenerator(dependencies)
{
    public override IReadOnlyList<MigrationCommand> Generate(IReadOnlyList<MigrationOperation> operations,
        IModel? model = null, MigrationsSqlGenerationOptions options = MigrationsSqlGenerationOptions.Default)
    {
        foreach (var operation in operations)
        {
            if (operation is AlterColumnOperation or AddPrimaryKeyOperation or DropPrimaryKeyOperation
                or AddUniqueConstraintOperation or DropUniqueConstraintOperation or DropForeignKeyOperation
                or AddCheckConstraintOperation or DropCheckConstraintOperation)
                throw new NotSupportedException($"{operation.GetType().Name} requires an explicit table rebuild on ZoneTree.Sql.");
        }

        if (!operations.Any(o => o is AddForeignKeyOperation)) return base.Generate(operations, model, options);

        // EF separates cyclic foreign keys from CREATE TABLE. ZoneTree allows
        // forward references but has no ALTER TABLE ADD CONSTRAINT.
        var rewritten = operations.ToList();
        foreach (var group in operations.OfType<AddForeignKeyOperation>().GroupBy(k => (k.Table, k.Schema)))
        {
            var index = rewritten.FindIndex(o => o is CreateTableOperation t &&
                t.Name == group.Key.Table && t.Schema == group.Key.Schema);
            if (index < 0)
                throw new NotSupportedException($"Adding a foreign key to existing table '{group.Key.Table}' requires a table rebuild.");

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
        return base.Generate(rewritten, model, options);
    }

    private string Quote(string name) => Dependencies.SqlGenerationHelper.DelimitIdentifier(name);

    protected override void Generate(RenameColumnOperation op, IModel? model, MigrationCommandListBuilder builder)
        => builder.Append($"ALTER TABLE {Quote(op.Table)} RENAME COLUMN {Quote(op.Name)} TO {Quote(op.NewName)};")
            .EndCommand();

    protected override void Generate(RenameTableOperation op, IModel? model, MigrationCommandListBuilder builder)
    {
        if (op.NewSchema != null) throw new NotSupportedException("ZoneTree.Sql has no schemas.");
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
            .Append(" GENERATED ALWAYS AS (").Append(op.ComputedColumnSql!).Append(")")
            .Append(op.IsStored == false ? " VIRTUAL" : " STORED");
    }
}
