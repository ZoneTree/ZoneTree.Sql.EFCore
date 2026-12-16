using Microsoft.EntityFrameworkCore.Scaffolding.Metadata;
using ZoneTree.Sql.Parsing;

namespace ZoneTree.Sql.EFCore;

internal static class ViewDependencies
{
    // CREATE VIEW binds immediately. Creation order is a useful tie-breaker
    // but an underlying view may have been dropped and recreated later.
    internal static void SetOrder(IEnumerable<DatabaseView> views)
    {
        var pending = views.ToDictionary(v => v.Name, StringComparer.OrdinalIgnoreCase);
        var order = 0;
        foreach (var name in pending.Keys.ToArray()) Visit(name);

        void Visit(string name)
        {
            if (!pending.Remove(name, out var view)) return;
            var definition = (CreateViewStatement)SqlParser.ParseOne((string)view[SchemaAnnotations.View]!);
            foreach (var reference in References(definition.Query)) Visit(reference);
            view[SchemaAnnotations.ViewOrder] = order++;
        }
    }

    private static IEnumerable<string> References(SqlNode? node) => node switch
    {
        SelectQuery { With: { } with } query => with.Tables.SelectMany(t => References(t.Query))
            .Concat(References(query.Body)).Except(with.Tables.Select(t => t.Name), StringComparer.OrdinalIgnoreCase),
        SelectQuery query => References(query.Body),
        CompoundBody compound => References(compound.Left).Concat(References(compound.Right)),
        SelectCore core => References(core.From),
        JoinSource join => References(join.Left).Concat(References(join.Right)),
        SubqueryReference subquery => References(subquery.Query),
        TableReference table => [table.Name.Name],
        _ => []
    };
}
