using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

namespace ZoneTree.Sql.EFCore;

// ZoneTree table functions can reference preceding FROM items directly.
// Derived tables cannot, so only inline simple json_each projections.
internal static class ApplyJoins
{
    internal static SelectExpression Rewrite(SelectExpression select, ISqlExpressionFactory sql)
    {
        TableExpressionBase[]? tables = null;
        ProjectionInliner? inliner = null;
        for (var i = 1; i < select.Tables.Count; i++)
        {
            if (select.Tables[i] is not (CrossApplyExpression or OuterApplyExpression)) continue;
            var apply = (JoinExpressionBase)select.Tables[i];
            var source = apply.Table;
            SqlExpression? predicate = null;
            if (source is SelectExpression
                {
                    Tables: [TableValuedFunctionExpression { Name: "json_each" } each],
                    IsDistinct: false, Limit: null, Offset: null, GroupBy: [], Having: null, Orderings: []
                } inner && inner.Projection.All(p => IsElement(p.Expression, each.Alias!)))
            {
                inliner ??= new ProjectionInliner();
                foreach (var column in inner.Projection)
                    inliner.Columns.Add((inner.Alias!, column.Alias), column.Expression);
                source = each;
                // Preserve WHERE null compensation. EF treats top-level join
                // equality as key equality and only accepts certain node kinds.
                if (inner.Predicate != null)
                    predicate = new SqlBinaryExpression(ExpressionType.AndAlso, inner.Predicate,
                        sql.Equal(sql.Constant(1), sql.Constant(1)), typeof(bool), inner.Predicate.TypeMapping);
            }
            else if (source is not TableValuedFunctionExpression { Name: "json_each" }
                && new Correlation(select.Tables, i).ReferencesOuter(source))
                continue;

            tables ??= select.Tables.ToArray();
            tables[i] = apply is OuterApplyExpression
                ? new LeftJoinExpression(source, predicate ?? sql.Equal(sql.Constant(1), sql.Constant(1)))
                : predicate == null ? new CrossJoinExpression(source) : new InnerJoinExpression(source, predicate);
        }
        if (tables == null) return select;
        var rewritten = select.Update(tables, select.Predicate, select.GroupBy, select.Having,
            select.Projection, select.Orderings, select.Offset, select.Limit);
        return inliner == null ? rewritten : (SelectExpression)inliner.Visit(rewritten);
    }

    private static bool IsElement(SqlExpression expression, string alias)
        => expression switch
        {
            ColumnExpression column => column.TableAlias == alias,
            SqlUnaryExpression { OperatorType: ExpressionType.Convert } cast => IsElement(cast.Operand, alias),
            JsonScalarExpression json => IsElement(json.Json, alias),
            _ => false
        };

    private sealed class ProjectionInliner : ExpressionVisitor
    {
        public readonly Dictionary<(string Alias, string Name), SqlExpression> Columns = new();

        protected override Expression VisitExtension(Expression node)
            => node is ColumnExpression column && Columns.TryGetValue((column.TableAlias, column.Name), out var expression)
                ? expression : base.VisitExtension(node);
    }

    private sealed class Correlation(IReadOnlyList<TableExpressionBase> tables, int count) : ExpressionVisitor
    {
        private bool _found;

        public bool ReferencesOuter(Expression source)
        {
            Visit(source);
            return _found;
        }

        protected override Expression VisitExtension(Expression node)
        {
            if (node is ColumnExpression column)
                for (var i = 0; i < count; i++)
                {
                    var table = tables[i] is JoinExpressionBase join ? join.Table : tables[i];
                    if (column.TableAlias == table.Alias) _found = true;
                }
            return _found ? node : base.VisitExtension(node);
        }
    }
}
