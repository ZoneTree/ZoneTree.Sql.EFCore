using Microsoft.EntityFrameworkCore.Migrations.Operations;
using ZoneTree.Sql.Parsing;

namespace ZoneTree.Sql.EFCore;

// DROP TABLE can cascade to dependents unknown to the model. Read the actual
// catalog in the migration transaction before executing any replacement DDL.
internal sealed class RebuildCheck : MigrationCommand
{
    private readonly string _table;
    private readonly HashSet<string> _indexes;
    private readonly HashSet<string> _columns;
    private readonly IRelationalCommand _check;
    private readonly DbContext _context;
    private readonly ITable _model;
    private readonly List<MigrationOperation> _changes;

    public RebuildCheck(MigrationsSqlGeneratorDependencies dependencies, ITable table, List<MigrationOperation> changes)
        : this(dependencies, table, changes, dependencies.CommandBuilderFactory.Create()
            .Append("SELECT type, name, tbl_name, sql FROM sqlite_master WHERE type <> 'view'").Build()) { }

    private RebuildCheck(MigrationsSqlGeneratorDependencies dependencies, ITable table,
        List<MigrationOperation> changes, IRelationalCommand check)
        : base(check, dependencies.CurrentContext.Context, dependencies.Logger)
    {
        _context = dependencies.CurrentContext.Context;
        _check = check;
        _table = table.Name;
        _model = table;
        _changes = changes;
        _indexes = table.Indexes.Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _columns = table.Columns.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var op in changes)
        {
            if (op is DropIndexOperation drop) _indexes.Add(drop.Name);
            if (op is RenameIndexOperation index) _indexes.Add(index.Name);
            if (op is DropColumnOperation column) _columns.Add(column.Name);
            if (op is RenameColumnOperation rename) _columns.Add(rename.Name);
        }
    }

    private void Check(DbDataReader row)
    {
        var target = _table.Equals(row.GetString(2), StringComparison.OrdinalIgnoreCase);
        var name = row.GetString(1);
        switch (row.GetString(0))
        {
            case "trigger" when target:
            case "index" when target && !row.IsDBNull(3) && !_indexes.Contains(name):
                throw Unsafe(name);
            case "table" when !row.IsDBNull(3):
                if (SqlParser.ParseOne(row.GetString(3)) is not CreateTableStatement table) throw Unsafe(name);
                if (table.Constraints.Any(c => References(c.ForeignKey)) ||
                    table.Columns.Any(c => c.Constraints.Any(k => References(k.ForeignKey)))) throw Unsafe(name);
                if (target && (table.AsSelect != null || table.WithoutRowid || table.Strict ||
                    table.Columns.Any(c => !_columns.Contains(c.Name) || c.Constraints.Any(k => k.AutoIncrement))
                    || table.Constraints.Any(c => c.AutoIncrement))) throw Unsafe(name);
                if (target) CheckConstraints(table, row.GetString(3));
                break;
        }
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

        bool SameColumns(IEnumerable<IColumn> model, IEnumerable<string?> existing)
            => model.Select(c => c.Name).SequenceEqual(existing.Select(name =>
            {
                foreach (var rename in _changes.OfType<RenameColumnOperation>())
                    if (rename.Name == name) name = rename.NewName;
                return name;
            }));
    }

    private bool References(ForeignKeyClause? fk) => _table.Equals(fk?.Table, StringComparison.OrdinalIgnoreCase);

    private NotSupportedException Unsafe(string name)
        => new($"Rebuilding '{_table}' could change or remove '{name}'. Use an explicit migration for this schema.");

    private RelationalCommandParameterObject Parameters(IRelationalConnection connection)
        => new(connection, null, null, _context, CommandLogger, CommandSource.Migrations);

    public override int ExecuteNonQuery(IRelationalConnection connection,
        IReadOnlyDictionary<string, object?>? parameterValues = null)
    {
        using var reader = _check.ExecuteReader(Parameters(connection));
        while (reader.Read()) Check(reader.DbDataReader);
        return 0;
    }

    public override async Task<int> ExecuteNonQueryAsync(IRelationalConnection connection,
        IReadOnlyDictionary<string, object?>? parameterValues = null, CancellationToken cancellationToken = default)
    {
        await using var reader = await _check.ExecuteReaderAsync(Parameters(connection), cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) Check(reader.DbDataReader);
        return 0;
    }
}
