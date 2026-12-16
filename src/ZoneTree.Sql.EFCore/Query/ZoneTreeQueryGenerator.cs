using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace ZoneTree.Sql.EFCore;

internal sealed class ZoneTreeQueryGeneratorFactory(QuerySqlGeneratorDependencies dependencies, IRelationalTypeMappingSource mappings) : IQuerySqlGeneratorFactory
{
    public QuerySqlGenerator Create() => new ZoneTreeQueryGenerator(dependencies, mappings.GetMapping(typeof(DateTime)));
}

internal sealed class ZoneTreeQueryGenerator(QuerySqlGeneratorDependencies dependencies, RelationalTypeMapping timestamp) : QuerySqlGenerator(dependencies)
{
    private readonly HashSet<string> _parameters = [];

    protected override Expression VisitUpdate(UpdateExpression update)
    {
        var select = update.SelectExpression;
        if (select.Tables.Count <= 2)
            return base.VisitUpdate(update);

        // The UPDATE target is visible to WHERE but not to ON in the FROM
        // clause. EF already lifts the target and the first source predicate.
        // TPT adds further inner joins, even after EF pushes down the source.
        TableExpressionBase[]? tables = null;
        var predicate = select.Predicate;
        var target = new TargetReference(update.Table.Alias);
        for (var i = 2; i < select.Tables.Count; i++)
        {
            if (select.Tables[i] is not InnerJoinExpression join || join.Table.Alias == update.Table.Alias
                || !target.IsReferencedBy(join.JoinPredicate))
                continue;

            tables ??= select.Tables.ToArray();
            tables[i] = new CrossJoinExpression(join.Table);
            predicate = predicate == null ? join.JoinPredicate
                : new SqlBinaryExpression(ExpressionType.AndAlso, predicate, join.JoinPredicate, typeof(bool), predicate.TypeMapping);
        }

        if (tables == null)
            return base.VisitUpdate(update);

        var rewritten = select.Update(tables, predicate, select.GroupBy, select.Having,
            select.Projection, select.Orderings, select.Offset, select.Limit);
        return base.VisitUpdate(update.Update(rewritten, update.ColumnValueSetters));
    }

    private sealed class TargetReference(string alias) : ExpressionVisitor
    {
        private bool _found;

        public bool IsReferencedBy(SqlExpression predicate)
        {
            _found = false;
            Visit(predicate);
            return _found;
        }

        protected override Expression VisitExtension(Expression node)
        {
            if (node is ColumnExpression column && column.TableAlias == alias) _found = true;
            return _found ? node : base.VisitExtension(node);
        }
    }

    protected override Expression VisitSqlFunction(SqlFunctionExpression function)
    {
        if (function is not { IsBuiltIn: true, Name: "<<" or ">>" or "REGEXP", Arguments: [var left, var right] })
            return base.VisitSqlFunction(function);

        // CLR masks shift counts. ZoneTree operates on 64-bit integers, so
        // narrow a shifted int back to its signed 32-bit value.
        var narrow = function.Name == "<<" && function.Type == typeof(int);
        if (narrow) Sql.Append("(((");
        Sql.Append("((");
        Visit(left);
        Sql.Append(") ").Append(function.Name).Append(" ((");
        Visit(right);
        Sql.Append(")");
        if (function.Name != "REGEXP") Sql.Append(function.Type == typeof(int) ? " & 31" : " & 63");
        Sql.Append("))");
        if (narrow) Sql.Append(" + 2147483648) & 4294967295) - 2147483648)");
        return function;
    }

    protected override Expression VisitSqlParameter(SqlParameterExpression parameter)
        => Parameter(parameter, false);

    private Expression Parameter(SqlParameterExpression parameter, bool collection)
    {
        var name = Dependencies.SqlGenerationHelper.GenerateParameterName(parameter.Name);
        if (_parameters.Add(name))
            Sql.AddParameter(new QueryParameter(parameter.InvariantName, name, parameter.TypeMapping!, parameter.IsNullable, collection));
        Sql.Append(name);
        return parameter;
    }

    // CAST parses the original offset and seven fractional digits into UTC
    // ticks. Apply it only to comparisons, preserving the offset on reads.
    private SqlExpression Instant(SqlExpression value)
        => value.TypeMapping?.Converter is DateTimeOffsetToStringConverter
                ? new SqlUnaryExpression(ExpressionType.Convert, value, typeof(DateTime), timestamp)
                : value;

    protected override Expression VisitSqlBinary(SqlBinaryExpression expression)
        => base.VisitSqlBinary(expression.OperatorType is ExpressionType.Equal or ExpressionType.NotEqual
            or ExpressionType.LessThan or ExpressionType.LessThanOrEqual
            or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual
                ? expression.Update(Instant(expression.Left), Instant(expression.Right))
                : expression);

    protected override Expression VisitOrdering(OrderingExpression ordering)
        => base.VisitOrdering(ordering.Update(Instant(ordering.Expression)));

    protected override void GenerateIn(InExpression expression, bool negated)
    {
        if (expression.ValuesParameter == null)
        {
            var item = Instant(expression.Item);
            if (item != expression.Item)
            {
                if (expression.Values != null)
                    expression = expression.Update(item, expression.Values.Select(Instant).ToArray());
                else if (expression.Subquery is { Projection: [var projection] } select)
                    expression = expression.Update(item, select.Update(select.Tables, select.Predicate,
                        select.GroupBy, select.Having, [projection.Update(Instant(projection.Expression))],
                        select.Orderings, select.Offset, select.Limit));
            }
            base.GenerateIn(expression, negated);
            return;
        }
        // A non-null string absent from a list containing NULL must still
        // produce false. Apply NOT after normalizing the SQL unknown result.
        var compensate = expression.ValuesParameter.TypeMapping?.ElementTypeMapping?.ClrType == typeof(string);
        if (compensate) Sql.Append(negated ? "NOT COALESCE(" : "COALESCE(");
        Visit(expression.Item);
        Sql.Append(!compensate && negated ? " NOT IN " : " IN ");
        Parameter(expression.ValuesParameter, true);
        if (compensate) Sql.Append(", 0)");
    }

    protected override string GetOperator(SqlBinaryExpression expression)
        => expression.OperatorType == ExpressionType.Add && expression.Type == typeof(string)
            ? " || " : base.GetOperator(expression);

    protected override void GenerateLimitOffset(SelectExpression select)
    {
        if (select.Limit == null && select.Offset == null) return;
        Sql.AppendLine().Append("LIMIT ");
        if (select.Limit == null) Sql.Append("-1");
        else Visit(select.Limit);
        if (select.Offset == null) return;
        Sql.Append(" OFFSET ");
        Visit(select.Offset);
    }

    protected override void GenerateSetOperationOperand(SetOperationBase operation, SelectExpression operand)
    {
        // EF emits VALUES as SELECT ... UNION ALL VALUES (...). Keep those
        // rows together when UNION, EXCEPT or INTERSECT is applied outside.
        if (operand.Limit == null && operand.Offset == null && operand.Tables is not [SetOperationBase or ValuesExpression])
        {
            Visit(operand);
            return;
        }
        Sql.Append("SELECT * FROM (");
        Visit(operand);
        Sql.Append(")");
    }

    protected override Expression VisitJsonScalar(JsonScalarExpression expression)
    {
        if (expression.Path.Count == 0) return Visit(expression.Json);
        // json_extract returns text for scalar leaves, even for JSON numbers.
        var storeType = expression.TypeMapping?.StoreType;
        var cast = storeType != null && storeType is not ("TEXT" or "JSON");
        if (cast) Sql.Append("CAST(");
        Sql.Append("json_extract(");
        Visit(expression.Json);
        Sql.Append(", '$");
        foreach (var segment in expression.Path)
        {
            if (segment.PropertyName is { } name)
            {
                Sql.Append(JsonProperty(name).Replace("'", "''"));
            }
            else
            {
                Sql.Append("[' || (");
                Visit(segment.ArrayIndex);
                Sql.Append(") || ']");
            }
        }
        Sql.Append("')");
        if (cast) Sql.Append(" AS ").Append(storeType!).Append(")");
        return expression;
    }

    internal static string JsonProperty(string name)
        => name.Length == 0 || name.IndexOfAny(['.', '[', ']', '"']) >= 0
            ? ".\"" + System.Text.Json.JsonEncodedText.Encode(name) + "\""
            : "." + name;

    internal static NotSupportedException UnsupportedApply(TableExpressionBase table)
        => new(table is CrossApplyExpression ? "ZoneTree.Sql does not support CROSS APPLY."
            : "ZoneTree.Sql does not support OUTER APPLY.");

    protected override Expression VisitCrossApply(CrossApplyExpression expression) => throw UnsupportedApply(expression);
    protected override Expression VisitOuterApply(OuterApplyExpression expression) => throw UnsupportedApply(expression);
}
