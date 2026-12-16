using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

namespace ZoneTree.Sql.EFCore;

internal sealed class ScalarVisitorFactory(RelationalSqlTranslatingExpressionVisitorDependencies dependencies)
    : IRelationalSqlTranslatingExpressionVisitorFactory
{
    public RelationalSqlTranslatingExpressionVisitor Create(QueryCompilationContext context,
        QueryableMethodTranslatingExpressionVisitor visitor) => new ScalarVisitor(dependencies, context, visitor);

    private sealed class ScalarVisitor(RelationalSqlTranslatingExpressionVisitorDependencies dependencies,
        QueryCompilationContext context, QueryableMethodTranslatingExpressionVisitor visitor)
        : RelationalSqlTranslatingExpressionVisitor(dependencies, context, visitor)
    {
        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            // EF turns a literal byte array in Enumerable calls into an inline
            // query root. Restore a single BLOB literal for binary equality.
            if (node.Method.DeclaringType == typeof(Enumerable) && node.Method.Name == nameof(Enumerable.SequenceEqual)
                && node.Arguments is [var left, InlineQueryRootExpression { ElementType: var type } root]
                && type == typeof(byte) && left.Type == typeof(byte[])
                && root.Values.All(v => v is ConstantExpression { Value: byte })
                && Visit(left) is SqlExpression column && column.TypeMapping?.ElementTypeMapping == null)
            {
                var bytes = root.Values.Select(v => (byte)((ConstantExpression)v).Value!).ToArray();
                var sql = Dependencies.SqlExpressionFactory;
                return sql.Equal(column, sql.Constant(bytes, column.TypeMapping));
            }
            return base.VisitMethodCall(node);
        }

        protected override Expression VisitUnary(UnaryExpression node)
            => node.NodeType == ExpressionType.ArrayLength && node.Operand.Type == typeof(byte[]) &&
               Visit(node.Operand) is SqlExpression bytes && bytes.TypeMapping?.ElementTypeMapping == null
                ? Dependencies.SqlExpressionFactory.Function("length", [bytes], true, [true], typeof(int))
                : base.VisitUnary(node);
    }
}

internal sealed class CollectionVisitorFactory(QueryableMethodTranslatingExpressionVisitorDependencies dependencies,
    RelationalQueryableMethodTranslatingExpressionVisitorDependencies relational)
    : IQueryableMethodTranslatingExpressionVisitorFactory
{
    public QueryableMethodTranslatingExpressionVisitor Create(QueryCompilationContext context)
        => new CollectionVisitor(dependencies, relational, (RelationalQueryCompilationContext)context);

    private sealed class CollectionVisitor : RelationalQueryableMethodTranslatingExpressionVisitor
    {
        private readonly RelationalQueryCompilationContext _context;

        public CollectionVisitor(QueryableMethodTranslatingExpressionVisitorDependencies dependencies,
            RelationalQueryableMethodTranslatingExpressionVisitorDependencies relational,
            RelationalQueryCompilationContext context) : base(dependencies, relational, context) => _context = context;

        private CollectionVisitor(CollectionVisitor parent) : base(parent) => _context = parent._context;
        protected override QueryableMethodTranslatingExpressionVisitor CreateSubqueryVisitor() => new CollectionVisitor(this);

        protected override ShapedQueryExpression TransformJsonQueryToTable(JsonQueryExpression json)
        {
            // json_each exposes each element as one value. A derived table
            // gives EF typed, named columns for the individual members.
            var aliases = _context.SqlAliasManager;
            var inner = aliases.GenerateTableAlias("element");
            var mappings = RelationalDependencies.TypeMappingSource;
            var text = mappings.GetMapping(typeof(string));
            var integer = mappings.GetMapping(typeof(int));
            var source = json.Path.Count == 0 ? (SqlExpression)json.JsonColumn :
                new JsonScalarExpression(json.JsonColumn, json.Path, typeof(string), text, json.IsNullable);
            var each = new TableValuedFunctionExpression(inner, "json_each", [source]);
            var value = new ColumnExpression("value", inner, typeof(string), text, nullable: true);
            var columns = new List<ProjectionExpression>();
            var type = json.StructuralType;
            foreach (var property in type.GetProperties())
            {
#if NET11_0_OR_GREATER
                if (json.FindJsonElement(property) is not { PropertyName: { } name } element) continue;
                var mapping = element.StoreTypeMapping!;
#else
                if (property.GetJsonPropertyName() is not { } name) continue;
                var mapping = property.GetRelationalTypeMapping();
#endif
                Add(name, Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType, mapping, property.IsNullable);
            }
            if (type is IEntityType entity)
            {
                foreach (var nav in entity.GetNavigations())
                {
                    if (!nav.ForeignKey.IsOwnership || nav.IsOnDependent || !nav.TargetEntityType.IsMappedToJson()) continue;
#if NET11_0_OR_GREATER
                    var name = json.GetJsonElement(nav).PropertyName!;
#else
                    var name = nav.TargetEntityType.GetJsonPropertyName()!;
#endif
                    Add(name, typeof(string), text, !nav.ForeignKey.IsRequiredDependent);
                }
            }
            foreach (var property in type.GetComplexProperties())
            {
#if NET11_0_OR_GREATER
                var name = json.GetJsonElement(property).PropertyName!;
#else
                var name = property.ComplexType.GetJsonPropertyName()!;
#endif
                Add(name, typeof(string), text, property.IsNullable);
            }

            var index = "__ordinal";
            while (columns.Any(p => p.Alias.Equals(index, StringComparison.OrdinalIgnoreCase))) index += "_";
            var key = new ColumnExpression("key", inner, typeof(string), text, nullable: false);
            columns.Add(new ProjectionExpression(RelationalDependencies.SqlExpressionFactory.Convert(key, typeof(int), integer), index));
            var outer = aliases.GenerateTableAlias("items");
#pragma warning disable EF1001
            var table = new SelectExpression(outer, [each], null, [], null, columns, false, [], null, null, aliases);
            var select = CreateSelect(json, table, index, typeof(int), integer);
#pragma warning restore EF1001
            select.AppendOrdering(new OrderingExpression(new ColumnExpression(index, outer, typeof(int), integer, false), true));
            var binding = new ProjectionBindingExpression(select, new ProjectionMember(), typeof(ValueBuffer));
            return new ShapedQueryExpression(select, new RelationalStructuralTypeShaperExpression(type, binding, false));

            void Add(string name, Type clr, RelationalTypeMapping mapping, bool nullable)
                => columns.Add(new ProjectionExpression(
                    new JsonScalarExpression(value, [new PathSegment(name)], clr, mapping, nullable), name));
        }

        protected override ShapedQueryExpression? TranslatePrimitiveCollection(SqlExpression collection,
            IProperty? property, string alias)
        {
            // Keep parameter lists on the native IN path. Stored arrays use
            // json_each, whose key and value are both text in ZoneTree.Sql.
            if (property?.GetElementType() is not { } element ||
                collection.TypeMapping?.ElementTypeMapping is not RelationalTypeMapping mapping)
                return null;

            var type = Nullable.GetUnderlyingType(element.ClrType) ?? element.ClrType;
            var text = RelationalDependencies.TypeMappingSource.GetMapping(typeof(string));
            var sql = RelationalDependencies.SqlExpressionFactory;
            var key = new ColumnExpression("key", alias, typeof(string), text, nullable: false);
            var value = new ColumnExpression("value", alias, typeof(string), text, element.IsNullable);
            var scalar = type == typeof(string) ? (SqlExpression)value : sql.Convert(value, type, mapping);
#pragma warning disable EF1001
            var select = new SelectExpression([new TableValuedFunctionExpression(alias, "json_each", [collection])],
                scalar, [(key, text.Comparer)], _context.SqlAliasManager);
#pragma warning restore EF1001
            select.AppendOrdering(new OrderingExpression(sql.Convert(key, typeof(int), RelationalDependencies.TypeMappingSource.GetMapping(typeof(int))), ascending: true));
            var nullable = element.ClrType;
            if (type.IsValueType && nullable == type && System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported)
                nullable = typeof(Nullable<>).MakeGenericType(type);
            Expression shaper = new ProjectionBindingExpression(select, new ProjectionMember(), nullable);
            if (element.ClrType != nullable) shaper = Expression.Convert(shaper, element.ClrType);
            return new ShapedQueryExpression(select, shaper);
        }
    }
}
