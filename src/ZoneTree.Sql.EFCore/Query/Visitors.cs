using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage.Json;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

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
        protected override Expression VisitBinary(BinaryExpression node)
        {
            var sql = Dependencies.SqlExpressionFactory;
            if (node.NodeType == ExpressionType.Subtract &&
                (Nullable.GetUnderlyingType(node.Type) ?? node.Type) == typeof(TimeSpan) &&
                (Nullable.GetUnderlyingType(node.Left.Type) ?? node.Left.Type) == typeof(DateTime) &&
                Visit(node.Left) is SqlExpression left && Visit(node.Right) is SqlExpression right)
            {
                // Both timestamps and durations use 100 ns ticks. Keep the
                // result's TimeSpan mapping separate from the operands.
                // Inline DateTime literals are quoted text, unlike parameters.
                SqlExpression Ticks(SqlExpression value) => value is SqlConstantExpression { Value: DateTime date }
                    ? sql.Constant(date.Ticks) : sql.Convert(value, typeof(long));
                return sql.Convert(sql.Subtract(Ticks(left), Ticks(right)), typeof(TimeSpan));
            }

            var result = base.VisitBinary(node);
            if (result is not SqlBinaryExpression { OperatorType: ExpressionType.ExclusiveOr } xor) return result;
            if (xor.Type == typeof(bool))
            {
                var different = sql.NotEqual(xor.Left, xor.Right);
                if (node.Type != typeof(bool?)) return different;
                var both = sql.AndAlso(sql.IsNotNull(xor.Left), sql.IsNotNull(xor.Right));
                return sql.Case([new CaseWhenClause(both, different)], null);
            }
            // ZoneTree supports &, | and ~. Avoid evaluating volatile calls twice.
            if (!Repeatable(xor.Left) || !Repeatable(xor.Right)) return QueryCompilationContext.NotTranslatedExpression;
            return sql.And(sql.Or(xor.Left, xor.Right), sql.Not(sql.And(xor.Left, xor.Right)));

            static bool Repeatable(SqlExpression value) => value switch
            {
                ColumnExpression or SqlParameterExpression or SqlConstantExpression => true,
                SqlUnaryExpression unary => Repeatable(unary.Operand),
                _ => false
            };
        }

        // EF stores byte arrays in a JSON document as Base64 strings. Use
        // the text converter for both comparisons and scalar projections.
        protected override Expression VisitMember(MemberExpression node)
        {
            var result = base.VisitMember(node);
            if (result is JsonScalarExpression { TypeMapping: ByteArrayTypeMapping { Converter: null } } json
                && json.Type == typeof(byte[]))
                return new JsonScalarExpression(json.Json, json.Path, json.Type, JsonBytes.Mapping, json.IsNullable);
            return result;
        }

        private static class JsonBytes
        {
            internal static readonly RelationalTypeMapping Mapping = (RelationalTypeMapping)
                new StringTypeMapping("TEXT", System.Data.DbType.String).WithComposedConverter(
                    new BytesToStringConverter(),
                    jsonValueReaderWriter: JsonByteArrayReaderWriter.Instance);
        }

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
        {
            var sql = Dependencies.SqlExpressionFactory;
            if (node.NodeType == ExpressionType.ArrayLength && node.Operand.Type == typeof(byte[]) &&
                Visit(node.Operand) is SqlExpression bytes && bytes.TypeMapping?.ElementTypeMapping == null)
            {
                if (bytes is JsonScalarExpression && bytes.TypeMapping == JsonBytes.Mapping)
                {
                    // Each non-padding Base64 character carries six bits.
                    var chars = sql.Function("rtrim", [bytes, sql.Constant("=")], true, [true, false], typeof(string));
                    var count = sql.Function("length", [chars], true, [true], typeof(int));
                    return sql.Divide(sql.Multiply(count, sql.Constant(3)), sql.Constant(4));
                }
                return sql.Function("length", [bytes], true, [true], typeof(int));
            }

            var result = base.VisitUnary(node);
            // A char is stored as text. Casting '3' to INTEGER yields 3, but
            // the CLR conversion to a numeric type must return 51.
            if (result is SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: var operand } cast &&
                operand.Type == typeof(char) && operand.TypeMapping?.Converter == null &&
                Type.GetTypeCode(cast.Type) is TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt16
                    or TypeCode.Double or TypeCode.Single or TypeCode.Decimal)
            {
                var code = sql.Function("unicode", [operand], true, [true], typeof(int));
                return cast.Type == typeof(int) ? code : sql.Convert(code, cast.Type, cast.TypeMapping);
            }
            return result;
        }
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

        protected override bool IsValidSelectExpressionForExecuteUpdate(SelectExpression select,
            TableExpressionBase target, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out TableExpression? table)
        {
            // UPDATE ... FROM cannot bind the target alias inside a later JOIN
            // predicate. Let EF join a projected subquery by primary key.
            table = null;
            return select.Tables.Count <= 2 && base.IsValidSelectExpressionForExecuteUpdate(select, target, out table);
        }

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

        // The array ordinal is intrinsic to json_each. Distinct can discard
        // this ordering without discarding an explicit user OrderBy.
        protected override bool IsNaturallyOrdered(SelectExpression select)
            => select is { Tables: [var table], Orderings: [{ IsAscending: true, Expression: var key }] }
                && IsOrdinal(table, key) || base.IsNaturallyOrdered(select);

        private static bool IsOrdinal(TableExpressionBase table, SqlExpression ordering)
        {
            if (table is ValuesExpression { ColumnNames: [var ordinal, _] })
                return ordering is ColumnExpression position && position.Name == ordinal && position.TableAlias == table.Alias;
            if (table is TableValuedFunctionExpression { Name: "json_each" })
                return ordering is SqlUnaryExpression
                {
                    OperatorType: ExpressionType.Convert, Operand: ColumnExpression { Name: "key" } key
                } && key.TableAlias == table.Alias;
            return table is SelectExpression { Tables: [TableValuedFunctionExpression { Name: "json_each" } each] } inner
                && ordering is ColumnExpression column && column.TableAlias == table.Alias
                && inner.Projection.Any(p => p.Alias == column.Name && IsOrdinal(each, p.Expression));
        }

        protected override ShapedQueryExpression? TranslateElementAtOrDefault(ShapedQueryExpression source,
            Expression index, bool returnDefault)
        {
            // OFFSET cannot reference an outer column. Filter by the original
            // array position when no intervening operator has changed it.
            if (source.QueryExpression is SelectExpression
                {
                    Tables: [var table], Predicate: null, GroupBy: [], Having: null, IsDistinct: false,
                    Offset: null, Limit: null, Orderings: [{ IsAscending: true, Expression: var key }]
                } select &&
                table is ValuesExpression or TableValuedFunctionExpression && IsOrdinal(table, key) &&
                TranslateExpression(index) is { } position)
            {
                var sql = RelationalDependencies.SqlExpressionFactory;
                select.ApplyPredicate(sql.Equal(key, position));
                select.ClearOrdering();
                select.ApplyLimit(sql.Constant(1, RelationalDependencies.TypeMappingSource.GetMapping(typeof(int))));
                return source;
            }
            return base.TranslateElementAtOrDefault(source, index, returnDefault);
        }

        protected override ShapedQueryExpression? TranslatePrimitiveCollection(SqlExpression collection,
            IProperty? property, string alias)
        {
            // EF.Parameter requests a single JSON parameter. Ordinary Contains
            // queries retain the provider's native IN list binding.
            var sql = RelationalDependencies.SqlExpressionFactory;
            if (collection is SqlParameterExpression)
                collection = sql.ApplyDefaultTypeMapping(collection);
            if (collection.TypeMapping?.ElementTypeMapping is not RelationalTypeMapping mapping) return null;
            var element = property?.GetElementType();
            var elementType = element?.ClrType ?? collection.Type.GetElementType() ??
                (collection.Type.GetGenericArguments() is [var item] ? item : mapping.ClrType);
            var type = Nullable.GetUnderlyingType(elementType) ?? elementType;
            var text = RelationalDependencies.TypeMappingSource.GetMapping(typeof(string));
            var key = new ColumnExpression("key", alias, typeof(string), text, nullable: false);
            var isNullable = element?.IsNullable ?? (!type.IsValueType || type != elementType);
            var value = new ColumnExpression("value", alias, typeof(string), text, isNullable);
            var scalar = type == typeof(string) ? (SqlExpression)value : sql.Convert(value, type, mapping);
#pragma warning disable EF1001
            var select = new SelectExpression([new TableValuedFunctionExpression(alias, "json_each", [collection])],
                scalar, [(key, text.Comparer)], _context.SqlAliasManager);
#pragma warning restore EF1001
            select.AppendOrdering(new OrderingExpression(sql.Convert(key, typeof(int), RelationalDependencies.TypeMappingSource.GetMapping(typeof(int))), ascending: true));
            var nullable = elementType;
            if (type.IsValueType && nullable == type && System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported)
                nullable = typeof(Nullable<>).MakeGenericType(type);
            Expression shaper = new ProjectionBindingExpression(select, new ProjectionMember(), nullable);
            if (elementType != nullable) shaper = Expression.Convert(shaper, elementType);
            return new ShapedQueryExpression(select, shaper);
        }
    }
}
