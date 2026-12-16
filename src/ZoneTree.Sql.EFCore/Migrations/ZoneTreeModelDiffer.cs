using Microsoft.EntityFrameworkCore.Migrations.Internal;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using ZoneTree.Sql.Parsing;

namespace ZoneTree.Sql.EFCore;

// EF owns ordinary indexes and CHECK constraints. SQL-only definitions live
// on the entity so they survive C# scaffolding and migration snapshots.
#pragma warning disable EF1001
internal sealed class ZoneTreeModelDiffer(MigrationsModelDiffer inner, ISqlGenerationHelper helper)
    : IMigrationsModelDiffer
{
    private enum Kind { Index, View, Triggers }
    private sealed record Definition(Kind Kind, string Name, string Sql, string Drop, int Order = 0);

    public bool HasDifferences(IRelationalModel? source, IRelationalModel? target)
        => inner.HasDifferences(source, target) || Changes(source, target, []).Count != 0;

    public IReadOnlyList<MigrationOperation> GetDifferences(IRelationalModel? source, IRelationalModel? target)
        => Changes(source, target, inner.GetDifferences(source, target));
#pragma warning restore EF1001

    private IReadOnlyList<MigrationOperation> Changes(IRelationalModel? source, IRelationalModel? target,
        IReadOnlyList<MigrationOperation> operations)
    {
        var before = Definitions(source).ToDictionary(d => (d.Kind, d.Name));
        var after = Definitions(target).ToDictionary(d => (d.Kind, d.Name));
        if (before.Count == 0 && after.Count == 0) return operations;

        bool Changed(Definition item)
        {
            var key = (item.Kind, item.Name);
            if (!before.TryGetValue(key, out var old) || !after.TryGetValue(key, out var current) ||
                old.Sql != current.Sql) return true;
            // DROP VIEW also removes its INSTEAD OF triggers.
            return item.Kind == Kind.Triggers &&
                before.GetValueOrDefault((Kind.View, item.Name))?.Sql != after.GetValueOrDefault((Kind.View, item.Name))?.Sql;
        }

        // Drop dependents first. Recreate indexes before views, and install
        // triggers last so copying/seeding data cannot fire them.
        var result = new List<MigrationOperation>();
        foreach (var item in before.Values.Where(Changed).OrderByDescending(d => d.Kind).ThenByDescending(d => d.Order))
            result.Add(new SqlOperation { Sql = item.Drop });
        result.AddRange(operations);
        foreach (var item in after.Values.Where(Changed).OrderBy(d => d.Kind).ThenBy(d => d.Order))
            result.Add(new SqlOperation { Sql = item.Sql });
        return result;
    }

    private IEnumerable<Definition> Definitions(IRelationalModel? model)
    {
        if (model == null) yield break;
        foreach (var entity in model.Model.GetEntityTypes())
        {
            var table = entity.GetTableName();
            if (table != null && model.FindTable(table, entity.GetSchema())?.IsExcludedFromMigrations == true)
                continue;

            var view = entity.GetViewName();
            if (entity[SchemaAnnotations.View] is string viewSql)
            {
                if (view == null || SqlParser.ParseOne(viewSql) is not CreateViewStatement { Temporary: false } ddl ||
                    !Matches(ddl.Name, view)) throw Invalid(entity, SchemaAnnotations.View);
                yield return new(Kind.View, view, Terminate(viewSql), $"DROP VIEW {Quote(view)};",
                    entity[SchemaAnnotations.ViewOrder] as int? ?? 0);
            }

            foreach (var annotation in entity.GetAnnotations())
            {
                if (!annotation.Name.StartsWith(SchemaAnnotations.Index, StringComparison.Ordinal)) continue;
                var name = annotation.Name[SchemaAnnotations.Index.Length..];
                if (annotation.Value is not string sql || SqlParser.ParseOne(sql) is not CreateIndexStatement index ||
                    !Matches(index.Name, name) || !Names.Equals(table, index.Table)) throw Invalid(entity, annotation.Name);
                yield return new(Kind.Index, name, Terminate(sql), $"DROP INDEX {Quote(name)};");
            }

            if (entity[SchemaAnnotations.Triggers] is not string triggerSql) continue;
            var owner = table ?? view ?? throw Invalid(entity, SchemaAnnotations.Triggers);
            var drops = new List<string>();
            foreach (var statement in SqlParser.Parse(triggerSql))
            {
                if (statement is not CreateTriggerStatement { Temporary: false } trigger ||
                    !Names.Equals(trigger.Table, owner) || !MainSchema(trigger.Name))
                    throw Invalid(entity, SchemaAnnotations.Triggers);
                drops.Add($"DROP TRIGGER {Quote(trigger.Name.Name)};");
            }
            if (drops.Count == 0) throw Invalid(entity, SchemaAnnotations.Triggers);
            yield return new(Kind.Triggers, owner, Terminate(triggerSql), string.Join("\n", drops));
        }
    }

    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static bool MainSchema(ObjectName name) => name.Schema == null || Names.Equals(name.Schema, "main");
    private static bool Matches(ObjectName name, string expected) => MainSchema(name) && Names.Equals(expected, name.Name);
    private string Quote(string name) => helper.DelimitIdentifier(name);
    private static string Terminate(string sql) => sql.TrimEnd().TrimEnd(';') + ";";
    private static InvalidOperationException Invalid(IEntityType entity, string annotation)
        => new($"The SQL in '{annotation}' does not match the mapping of '{entity.Name}'. Check the object name and owner.");
}
