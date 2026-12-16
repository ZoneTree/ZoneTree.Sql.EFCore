using Microsoft.EntityFrameworkCore.Migrations.Operations;
using ZoneTree.Sql.Parsing;

namespace ZoneTree.Sql.EFCore;

internal sealed partial class RebuildCommand
{
    private void CheckTable(CreateTableStatement table, string sql)
    {
        var columns = _model.Columns.Select(c => c.Name).ToHashSet(Names);
        columns.UnionWith(_changes.OfType<DropColumnOperation>().Select(c => c.Name));
        if (table.WithoutRowid || table.Strict || table.Columns.Any(c => !columns.Contains(c.Name)))
            throw Unsafe(_model.Name);
        CheckConstraints(table, sql);
    }

    // A replacement is generated solely from the target model. Never assume
    // that an anonymous constraint or a matching name implies the same rule.
    private void CheckConstraints(CreateTableStatement table, string sql)
    {
        foreach (var column in table.Columns)
        foreach (var rule in column.Constraints)
        {
            switch (rule.Kind)
            {
                case ColumnConstraintKind.Check:
                    CheckExpression(rule.Name, rule.Expression);
                    break;
                case ColumnConstraintKind.Unique:
                case ColumnConstraintKind.PrimaryKey:
                    CheckKey(rule.Name, [column.Name], rule.Kind == ColumnConstraintKind.PrimaryKey,
                        rule.Descending || rule.OnConflict != ConflictAction.Default);
                    break;
                case ColumnConstraintKind.References:
                    CheckReference(rule.Name, [column.Name], rule.ForeignKey);
                    break;
            }
        }

        foreach (var rule in table.Constraints)
        {
            switch (rule.Kind)
            {
                case TableConstraintKind.Check:
                    CheckExpression(rule.Name, rule.Check);
                    break;
                case TableConstraintKind.Unique:
                case TableConstraintKind.PrimaryKey:
                    CheckKey(rule.Name, rule.Columns.Select(c => (c.Expression as ColumnExpr)?.Column).ToArray(),
                        rule.Kind == TableConstraintKind.PrimaryKey, rule.OnConflict != ConflictAction.Default ||
                        rule.Columns.Any(c => c.Descending || c.Collation != null));
                    break;
                case TableConstraintKind.ForeignKey:
                    CheckReference(rule.Name, rule.ForeignKeyColumns, rule.ForeignKey);
                    break;
            }
        }

        void CheckExpression(string? name, Expr expression)
        {
            if (name != null && _changes.OfType<DropCheckConstraintOperation>().Any(d => d.Name == name)) return;
            var text = sql[expression.Start..expression.End].Trim();
            if (!_model.CheckConstraints.Any(c => c.Name == name && c.Sql.Trim() == text))
                throw Unsafe(name ?? "anonymous CHECK");
        }

        void CheckKey(string? name, IEnumerable<string?> columns, bool primary, bool custom)
        {
            if (name != null && (primary
                ? _changes.OfType<DropPrimaryKeyOperation>().Any(d => d.Name == name)
                : _changes.OfType<DropUniqueConstraintOperation>().Any(d => d.Name == name))) return;
            if (custom || !_model.UniqueConstraints.Any(k => k.GetIsPrimaryKey() == primary &&
                (k.Name == name || primary && name == null) && SameColumns(k.Columns, columns)))
                throw Unsafe(name ?? (primary ? "anonymous PRIMARY KEY" : "anonymous UNIQUE"));
        }

        void CheckReference(string? name, IEnumerable<string> columns, ForeignKeyClause fk)
        {
            if (name != null && _changes.OfType<DropForeignKeyOperation>().Any(d => d.Name == name)) return;
            if (fk.Deferrable || fk.OnUpdate != ForeignKeyAction.NoAction || fk.Columns == null ||
                !_model.ForeignKeyConstraints.Any(k => k.Name == name && k.PrincipalTable.Name == fk.Table &&
                    k.OnDeleteAction.ToString() == fk.OnDelete.ToString() && SameColumns(k.Columns, columns) &&
                    k.PrincipalColumns.Select(c => c.Name).SequenceEqual(fk.Columns)))
                throw Unsafe(name ?? "anonymous FOREIGN KEY");
        }

        static bool SameColumns(IEnumerable<IColumn> model, IEnumerable<string?> existing)
            => model.Select(c => c.Name).SequenceEqual(existing);
    }

    private NotSupportedException Unsafe(string name)
        => new($"Rebuilding '{_model.Name}' could change or remove '{name}'. Use an explicit migration for this schema.");
}
