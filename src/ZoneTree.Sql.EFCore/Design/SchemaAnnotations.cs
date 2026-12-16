using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ZoneTree.Sql.Parsing;

namespace ZoneTree.Sql.EFCore;

internal static class SchemaAnnotations
{
    internal const string Check = "ZoneTree:Check:";
    internal const string Index = "ZoneTree:IndexSql:";
    internal const string Triggers = "ZoneTree:TriggersSql";
    internal const string View = "ZoneTree:ViewSql";
    internal const string ViewOrder = "ZoneTree:ViewOrder";

    // EF requires a model name even for anonymous checks. Reserve every
    // declared name first, including table constraints following the columns.
    internal static IEnumerable<(string Name, string Sql, bool Anonymous)> Checks(CreateTableStatement table, string sql)
    {
        var rules = table.Columns.SelectMany(c => c.Constraints)
            .Where(c => c.Kind == ColumnConstraintKind.Check).Select(c => (c.Name, c.Expression))
            .Concat(table.Constraints.Where(c => c.Kind == TableConstraintKind.Check)
                .Select(c => (c.Name, Expression: c.Check))).ToList();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, _) in rules)
            if (!string.IsNullOrEmpty(name) && !names.Add(name))
                throw new NotSupportedException($"Table '{table.Name.Name}' has multiple CHECK constraints named '{name}'.");

        var id = 0;
        foreach (var (name, expression) in rules)
        {
            var key = name;
            if (string.IsNullOrEmpty(key))
            {
                do key = $"CK_{table.Name.Name}_{++id}";
                while (!names.Add(key));
            }
            yield return (key, sql[expression.Start..expression.End].Trim(), string.IsNullOrEmpty(name));
        }
    }
}

// DatabaseTable has no check constraint collection. Turn the temporary
// scaffolding annotations into EF's standard table configuration in C#.
internal sealed class ZoneTreeAnnotationCodeGenerator(AnnotationCodeGeneratorDependencies dependencies)
    : AnnotationCodeGenerator(dependencies)
{
    protected override MethodCallCodeFragment? GenerateFluentApi(IEntityType entityType, IAnnotation annotation)
    {
        if (!annotation.Name.StartsWith(SchemaAnnotations.Check, StringComparison.Ordinal))
            return base.GenerateFluentApi(entityType, annotation);

        var constraint = new MethodCallCodeFragment(nameof(TableBuilder.HasCheckConstraint),
            annotation.Name[SchemaAnnotations.Check.Length..], annotation.Value);
        return new MethodCallCodeFragment(nameof(RelationalEntityTypeBuilderExtensions.ToTable),
            new NestedClosureCodeFragment("t", constraint));
    }
}
