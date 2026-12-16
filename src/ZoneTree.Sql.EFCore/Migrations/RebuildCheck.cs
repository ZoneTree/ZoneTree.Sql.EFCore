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
                if (target && (table.AsSelect != null || table.WithoutRowid ||
                    table.Columns.Any(c => !_columns.Contains(c.Name) || c.Constraints.Any(k => k.AutoIncrement))
                    || table.Constraints.Any(c => c.AutoIncrement))) throw Unsafe(name);
                break;
        }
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
