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
        public override SqlExpression GenerateGreatest(IReadOnlyList<SqlExpression> values, Type type)
            => Extremum("max", values, type);

        public override SqlExpression GenerateLeast(IReadOnlyList<SqlExpression> values, Type type)
            => Extremum("min", values, type);

        private SqlExpression Extremum(string name, IReadOnlyList<SqlExpression> values, Type type)
            => Dependencies.SqlExpressionFactory.Function(name, values, true, Enumerable.Repeat(true, values.Count),
                type, values.FirstOrDefault(e => e.TypeMapping != null)?.TypeMapping);

        protected override Expression VisitNew(NewExpression node)
        {
            if (node.Type == typeof(DateTimeOffset) && node.Arguments is [var date, var duration]
                && Visit(duration) is SqlConstantExpression { Value: TimeSpan offset }
                && date.Type == typeof(DateTime) && Visit(date) is SqlExpression clock
                && Translator.AtOffset(Dependencies.SqlExpressionFactory, clock, offset) is { } result)
                return result;
            return base.VisitNew(node);
        }

        protected override Expression VisitBinary(BinaryExpression node)
        {
            var sql = Dependencies.SqlExpressionFactory;
            if (node.NodeType == ExpressionType.ArrayIndex && node.Left.Type == typeof(byte[]) &&
                Visit(node.Left) is SqlExpression { TypeMapping: ByteArrayTypeMapping { Converter: null } } blob &&
                Visit(node.Right) is SqlExpression index)
                return ByteAt(blob, index);

            if (node.NodeType is ExpressionType.LeftShift or ExpressionType.RightShift &&
                Visit(node.Left) is SqlExpression operand && Visit(node.Right) is SqlExpression count &&
                (operand.Type == typeof(int) || operand.Type == typeof(long)))
                return sql.Function(node.NodeType == ExpressionType.LeftShift ? "<<" : ">>",
                    [operand, count], true, [true, true], operand.Type, operand.TypeMapping);
            if (node.NodeType == ExpressionType.Subtract &&
                (Nullable.GetUnderlyingType(node.Type) ?? node.Type) == typeof(TimeSpan) &&
                (Nullable.GetUnderlyingType(node.Left.Type) ?? node.Left.Type) is var temporal &&
                (temporal == typeof(DateTime) || temporal == typeof(TimeOnly)) &&
                Visit(node.Left) is SqlExpression left && Visit(node.Right) is SqlExpression right)
            {
                SqlExpression difference = sql.Subtract(Translator.TemporalTicks(sql, left), Translator.TemporalTicks(sql, right));
                if (temporal == typeof(TimeOnly))
                {
                    var day = sql.Constant(TimeSpan.TicksPerDay);
                    difference = sql.Modulo(sql.Add(difference, day), day);
                }
                return sql.Convert(difference, typeof(TimeSpan));
            }

            var result = base.VisitBinary(node);
            // EF compares an owned JSON reference with a parameter using
            // the owner's key. A missing reference still has an owner, so for
            // a null parameter use the same JSON path test as an inline null.
            if (node.NodeType is ExpressionType.Equal or ExpressionType.NotEqual &&
                result is SqlBinaryExpression comparison &&
                (node.Left is QueryParameterExpression ? node.Right :
                    node.Right is QueryParameterExpression ? node.Left : null) is
                StructuralTypeShaperExpression { StructuralType: IEntityType, ValueBufferExpression: JsonQueryExpression } owned)
            {
                // All key components are null when EF extracts them from a
                // null entity. A populated entity has a non-null primary key.
                while (comparison is { OperatorType: ExpressionType.AndAlso or ExpressionType.OrElse,
                           Left: SqlBinaryExpression part })
                    comparison = part;
                if ((comparison.Left as SqlParameterExpression ?? comparison.Right as SqlParameterExpression) is { } key &&
                    base.VisitBinary(Expression.MakeBinary(node.NodeType, owned, Expression.Constant(null, owned.Type)))
                        is SqlExpression whenNull)
                    return sql.Case([new CaseWhenClause(sql.IsNull(key), whenNull)], (SqlExpression)result);
            }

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

        private static readonly byte[] ByteValues = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();

        private SqlExpression ByteAt(SqlExpression blob, SqlExpression index)
        {
            // Search in a BLOB containing every possible byte in order.
            // Text conversions lose zero bytes and invalid UTF-8 sequences.
            var sql = Dependencies.SqlExpressionFactory;
            var one = sql.Constant(1);
            var position = sql.Add(index, one);
            var value = sql.Function("substr", [blob, position, one], true, [true, true, false], typeof(byte[]), blob.TypeMapping);
            var offset = sql.Function("instr", [sql.Constant(ByteValues, blob.TypeMapping), value],
                true, [false, true], typeof(int));
            var length = sql.Function("length", [blob], true, [true], typeof(int));
            var valid = sql.AndAlso(sql.GreaterThanOrEqual(index, sql.Constant(0)), sql.LessThan(index, length));
            return sql.Case([new CaseWhenClause(valid, sql.Convert(sql.Subtract(offset, one), typeof(byte)))], null);
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            var sql = Dependencies.SqlExpressionFactory;
            if (node.Method.DeclaringType == typeof(string) && node.Method.Name == nameof(string.Join)
                && node.Arguments is [var delimiter, NewArrayExpression { Expressions: var items } array]
                && array.Type == typeof(string[]) && delimiter.Type == typeof(string)
                && Visit(delimiter) is SqlExpression separator)
            {
                if (items.Count == 0) return sql.Constant("");
                var args = new List<SqlExpression> { sql.Coalesce(separator, sql.Constant("")) };
                foreach (var item in items)
                {
                    if (Visit(item) is not SqlExpression part) return QueryCompilationContext.NotTranslatedExpression;
                    args.Add(sql.Coalesce(part, sql.Constant("")));
                }
                return sql.Function("concat_ws", args, false, Enumerable.Repeat(false, args.Count), typeof(string));
            }
            if (node.Method.DeclaringType == typeof(Enumerable) && node.Arguments is [var source, ..]
                && source.Type == typeof(byte[]) && node.Method.Name is "Any" or "First" or "Contains" or "ElementAt"
                && Visit(source) is SqlExpression { TypeMapping: ByteArrayTypeMapping { Converter: null } } blob)
            {
                if (node.Arguments.Count == 1)
                {
                    if (node.Method.Name == nameof(Enumerable.First)) return ByteAt(blob, sql.Constant(0));
                    if (node.Method.Name == nameof(Enumerable.Any))
                        return sql.GreaterThan(sql.Function("length", [blob], true, [true], typeof(int)), sql.Constant(0));
                }
                if (node.Arguments.Count == 2 && Visit(node.Arguments[1]) is SqlExpression item)
                {
                    if (node.Method.Name == nameof(Enumerable.ElementAt) && item.Type == typeof(int))
                        return ByteAt(blob, item);
                    if (node.Method.Name == nameof(Enumerable.Contains) && item.Type == typeof(byte))
                    {
                        SqlExpression needle = item is SqlConstantExpression { Value: byte b }
                            ? sql.Constant(new byte[] { b }, blob.TypeMapping)
                            : sql.Function("unhex", [sql.Function("printf", [sql.Constant("%02X"), item],
                                true, [false, true], typeof(string))], true, [true], typeof(byte[]), blob.TypeMapping);
                        return sql.GreaterThan(sql.Function("instr", [blob, needle], true, [true, true], typeof(int)), sql.Constant(0));
                    }
                }
            }

            // EF turns a literal byte array in Enumerable calls into an inline
            // query root. Restore a single BLOB literal for binary equality.
            if (node.Method.DeclaringType == typeof(Enumerable) && node.Method.Name == nameof(Enumerable.SequenceEqual)
                && node.Arguments is [var left, InlineQueryRootExpression { ElementType: var type } root]
                && type == typeof(byte) && left.Type == typeof(byte[])
                && root.Values.All(v => v is ConstantExpression { Value: byte })
                && Visit(left) is SqlExpression column && column.TypeMapping?.ElementTypeMapping == null)
            {
                var bytes = root.Values.Select(v => (byte)((ConstantExpression)v).Value!).ToArray();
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

        protected override Expression VisitExtension(Expression node)
        {
            var result = base.VisitExtension(node);
            // EF can assign IQueryable<T> to the Value column of SqlQuery<T>.
            // A composed projection then casts it to T in SQL, coercing bad
            // data before the reader has a chance to check the store type.
            if (node is QueryRootExpression root &&
                result is ShapedQueryExpression { QueryExpression: SelectExpression { Tables: [FromSqlExpression] } select } query)
            {
                var shaper = query.ShaperExpression is UnaryExpression { NodeType: ExpressionType.Convert } cast
                    ? cast.Operand : query.ShaperExpression;
                if (shaper is ProjectionBindingExpression { ProjectionMember: { } member } binding
                    && select.GetProjection(binding) is ColumnExpression column && column.Type == root.Type)
                {
                    var type = Nullable.GetUnderlyingType(root.ElementType) ?? root.ElementType;
                    select.ReplaceProjection(new Dictionary<ProjectionMember, Expression>
                    {
                        [member] = new ColumnExpression(column.Name, column.TableAlias, type, column.TypeMapping, column.IsNullable)
                    });
                }
            }
            return result;
        }

        protected override bool IsValidSelectExpressionForExecuteUpdate(SelectExpression select,
            TableExpressionBase target, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out TableExpression? table)
        {
            // Inner joins can be lifted into WHERE. Preserve the subquery
            // fallback when a later outer join could depend on the target.
            table = null;
            return (select.Tables.Count <= 2 || select.Tables.Skip(1).All(t => t is InnerJoinExpression or CrossJoinExpression))
                && base.IsValidSelectExpressionForExecuteUpdate(select, target, out table);
        }

        protected override SqlExpression? GenerateJsonPartialUpdateSetter(
            Expression target, SqlExpression value, ref SqlExpression? existingSetterValue)
        {
            var (column, path, fragment) = target switch
            {
                JsonScalarExpression { Json: ColumnExpression c } scalar
                    => (c, scalar.Path, scalar.TypeMapping?.ElementTypeMapping != null),
                JsonQueryExpression query => (query.JsonColumn, query.Path, true),
                _ => throw new InvalidOperationException("Expected a mapped JSON member.")
            };

            var sql = RelationalDependencies.SqlExpressionFactory;
            var text = RelationalDependencies.TypeMappingSource.GetMapping(typeof(string));
            // json_set quotes text unless it comes from a JSON function.
            // EF renders Boolean literals as 1/0, so restore their store type.
            if (fragment)
                value = sql.Function("json", [value], true, [true], typeof(string), text);
            else if ((value.TypeMapping?.Converter?.ProviderClrType ?? value.Type) == typeof(bool))
                value = sql.Convert(value, typeof(bool), RelationalDependencies.TypeMappingSource.GetMapping(typeof(bool)));

            // One assignment and one parse of the document for all setters.
            var args = existingSetterValue is SqlFunctionExpression { Name: "json_set", Arguments: { } previous }
                ? new List<SqlExpression>(previous)
                : [existingSetterValue ?? column];
            args.Add(JsonPath(path));
            args.Add(value);
            var propagation = new bool[args.Count];
            propagation[0] = true;
            var result = sql.Function("json_set", args, true, propagation, typeof(string), column.TypeMapping);
            if (existingSetterValue == null) return result;
            existingSetterValue = result;
            return null;

            SqlExpression JsonPath(IReadOnlyList<PathSegment> segments)
            {
                var literal = "$";
                SqlExpression? prefix = null;
                foreach (var segment in segments)
                {
                    if (segment.PropertyName is { } name)
                        literal += ZoneTreeQueryGenerator.JsonProperty(name);
                    else if (segment.ArrayIndex is SqlConstantExpression { Value: int index })
                        literal += FormattableString.Invariant($"[{index}]");
                    else
                    {
                        var start = sql.Constant(literal + "[", text);
                        prefix = sql.Add(prefix == null ? start : sql.Add(prefix, start, text),
                            sql.Convert(segment.ArrayIndex!, typeof(string), text), text);
                        literal = "]";
                    }
                }
                var suffix = sql.Constant(literal, text);
                return prefix == null ? suffix : sql.Add(prefix, suffix, text);
            }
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
                // A direct index is also a writable JSON path in ExecuteUpdate.
                // Keep projections and composed collections on the subquery path.
                if (!returnDefault && table is TableValuedFunctionExpression { Name: "json_each", Arguments: [SqlExpression array] }
                    && array is ColumnExpression or JsonScalarExpression
                    && (position is not SqlConstantExpression { Value: int i } || i >= 0)
                    && (source.ShaperExpression is UnaryExpression { NodeType: ExpressionType.Convert } cast
                        ? cast.Operand : source.ShaperExpression) is ProjectionBindingExpression binding
                    && select.GetProjection(binding) is SqlExpression projection
                    && (projection is SqlUnaryExpression { OperatorType: ExpressionType.Convert } convert
                        ? convert.Operand : projection) is ColumnExpression { Name: "value" } element
                    && element.TableAlias == table.Alias)
                {
                    var path = new PathSegment(position);
                    var scalar = array is JsonScalarExpression nested
                        ? new JsonScalarExpression(nested.Json, [.. nested.Path, path], projection.Type, projection.TypeMapping, true)
                        : new JsonScalarExpression(array, [path], projection.Type, projection.TypeMapping, true);
#pragma warning disable EF1001
                    return source.UpdateQueryExpression(new SelectExpression(scalar, _context.SqlAliasManager));
#pragma warning restore EF1001
                }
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
