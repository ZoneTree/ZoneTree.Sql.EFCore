using Microsoft.EntityFrameworkCore.Migrations.Operations;
using ZoneTree.Sql.Parsing;

namespace ZoneTree.Sql.EFCore;

internal sealed partial class RebuildCommand
{
    internal const string DeferOn = "PRAGMA defer_foreign_keys = ON;";
    internal const string DeferOff = "PRAGMA defer_foreign_keys = OFF;";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    internal sealed record RebuildPlan(List<string> Statements, HashSet<string> Tables, bool Defer, HashSet<string> CheckKeys);
    private sealed record Source(string Name, string Sql, CreateTableStatement Definition);
    private sealed record Backup(string Table, string Stage, string Columns, string Definition);
    private sealed record Reference(string Child, ForeignKeyClause Key);

    private string Quote(string name) => _dependencies.SqlGenerationHelper.DelimitIdentifier(name);

    internal RebuildPlan Plan(List<Entry> catalog)
    {
        var sources = new Dictionary<string, Source>(Names);
        var references = new List<Reference>();
        foreach (var row in catalog)
        {
            if (row.Type == "temporary") throw Unsafe(row.Name);
            if (row.Type != "table") continue;
            if (row.Sql == null || SqlParser.ParseOne(row.Sql) is not CreateTableStatement table ||
                !Names.Equals(table.Name.Name, row.Name)) throw Unsafe(row.Name);
            sources.Add(row.Name, new(row.Name, row.Sql, table));
            foreach (var key in table.Constraints.Select(c => c.ForeignKey)
                .Concat(table.Columns.SelectMany(c => c.Constraints).Select(c => c.ForeignKey)))
                if (key != null) references.Add(new(row.Name, key));
        }

        if (!sources.TryGetValue(_model.Name, out var root)) throw Unsafe(_model.Name);
        CheckTable(root.Definition, root.Sql);

        // DROP still runs CASCADE, SET NULL and SET DEFAULT during deferral.
        // ZoneTree.Sql 1.0.7 also enforces RESTRICT immediately. Copy those
        // children first, leaves to root. Only NO ACTION can stay in place.
        var incoming = references.ToLookup(r => r.Key.Table, Names);
        var affected = new HashSet<string>(Names);
        var active = new HashSet<string>(Names);
        var children = new List<Backup>();
        var checkKeys = new HashSet<string>(Names);
        if (_model.ForeignKeyConstraints.Any()) checkKeys.Add(_model.Name);
        var defer = _model.ForeignKeyConstraints.Any(f => Names.Equals(f.PrincipalTable.Name, _model.Name));
        Visit(root);
        return BuildPlan(catalog, children, new([], affected, defer, checkKeys));

        void Visit(Source source)
        {
            if (!active.Add(source.Name)) throw Unsafe($"cyclic delete actions at {source.Name}");
            if (affected.Add(source.Name))
            {
                var table = source.Definition;
                if (table.AsSelect != null || table.Columns.Any(c => c.Constraints.Any(k => k.AutoIncrement)) ||
                    table.Constraints.Any(c => c.AutoIncrement)) throw Unsafe(source.Name);
                var stage = (source == root ? "__ef_rebuild_" : "__ef_backup_") + source.Name;
                if (incoming.Contains(stage) || sources.ContainsKey(stage)) throw Unsafe(stage);
                foreach (var reference in incoming[source.Name])
                {
                    checkKeys.Add(reference.Child);
                    if (Names.Equals(reference.Child, source.Name) ||
                        reference.Key.OnDelete == ForeignKeyAction.NoAction)
                        defer = true;
                    else
                        Visit(sources[reference.Child]);
                }
                if (source != root)
                    children.Add(new(Quote(source.Name), Quote(stage), CopyColumns(source), Terminate(source.Sql)));
            }
            active.Remove(source.Name);
        }
    }

    private RebuildPlan BuildPlan(List<Entry> catalog, List<Backup> children, RebuildPlan plan)
    {
        var statements = plan.Statements;
        foreach (var child in children)
        {
            statements.Add($"CREATE TABLE {child.Stage} AS SELECT {child.Columns} FROM {child.Table};");
            statements.Add($"DROP TABLE {child.Table};");
        }

        statements.AddRange(_replacement.Select(command => command.CommandText));
        children.Reverse();
        statements.AddRange(children.Select(child => child.Definition));

        // Explicit index operations belong to the target model. Preserve other
        // user-defined indexes, including expressions and WHERE predicates.
        var indexes = _model.Indexes.Select(i => i.Name).ToHashSet(Names);
        indexes.UnionWith(_changes.OfType<DropIndexOperation>().Select(i => i.Name));
        indexes.UnionWith(_changes.OfType<RenameIndexOperation>().Select(i => i.Name));
        var triggers = new List<string>();
        var views = new List<string>();
        foreach (var row in catalog)
        {
            switch (row.Type)
            {
                case "index" when plan.Tables.Contains(row.Owner) && row.Sql != null:
                    if (Names.Equals(row.Owner, _model.Name) && indexes.Contains(row.Name)) break;
                    if (SqlParser.ParseOne(row.Sql) is not CreateIndexStatement index ||
                        !Names.Equals(index.Name.Name, row.Name) || !Names.Equals(index.Table, row.Owner))
                        throw Unsafe(row.Name);
                    statements.Add(Terminate(row.Sql));
                    break;
                case "trigger":
                    if (row.Sql == null) throw Unsafe(row.Name);
                    if (Mentions(row.Sql, _model.Name) && _changes.OfType<DropColumnOperation>().Any(c => Mentions(row.Sql, c.Name)))
                        throw Unsafe(row.Name);
                    if (!plan.Tables.Contains(row.Owner)) break;
                    if (SqlParser.ParseOne(row.Sql) is not CreateTriggerStatement trigger ||
                        !Names.Equals(trigger.Name.Name, row.Name) || !Names.Equals(trigger.Table, row.Owner))
                        throw Unsafe(row.Name);
                    triggers.Add(Terminate(row.Sql));
                    break;
                case "view" when row.Sql != null && Mentions(row.Sql, _model.Name):
                    views.Add($"SELECT * FROM {Quote(row.Name)} LIMIT 0;");
                    break;
            }
        }

        // All referenced UNIQUE indexes must exist before restoring data.
        // Restore rows parent-first, with user triggers installed last.
        foreach (var child in children)
        {
            statements.Add($"INSERT OR ABORT INTO {child.Table} ({child.Columns}) SELECT {child.Columns} FROM {child.Stage};");
            statements.Add($"DROP TABLE {child.Stage};");
        }
        statements.AddRange(triggers);
        statements.AddRange(views);
        return plan;
    }

    private string CopyColumns(Source source)
    {
        var table = source.Definition;
        var names = table.Columns.Where(c => !c.Constraints.Any(k => k.Kind == ColumnConstraintKind.Generated))
            .Select(c => c.Name).ToList();
        if (!table.Constraints.Any(c => c.Kind == TableConstraintKind.PrimaryKey) &&
            !table.Columns.Any(c => c.Constraints.Any(k => k.Kind == ColumnConstraintKind.PrimaryKey)))
        {
            var rowid = new[] { "rowid", "oid", "_rowid_" }.FirstOrDefault(n => !table.Columns.Any(c => Names.Equals(n, c.Name)));
            names.Add(rowid ?? throw Unsafe(source.Name));
        }
        return string.Join(", ", names.Select(Quote));
    }

    private static bool Mentions(string sql, string name)
        => sql.Contains(name, StringComparison.OrdinalIgnoreCase) ||
           sql.Contains(name.Replace("\"", "\"\""), StringComparison.OrdinalIgnoreCase);

    private static string Terminate(string sql) => sql.TrimEnd().TrimEnd(';') + ";";
}
