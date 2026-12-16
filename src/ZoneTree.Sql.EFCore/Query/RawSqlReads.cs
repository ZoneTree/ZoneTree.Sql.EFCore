using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

namespace ZoneTree.Sql.EFCore;

// The drivers allow coercion in typed accessors, including NULL to false
// and non-numeric text to zero. Raw SQL has no model-checked result schema.
// Guard typed reads inside EF's own nullable branches and diagnostic handlers.
internal sealed class RawSqlReads(bool detailedErrors, bool buffering) : ExpressionVisitor
{
    internal static bool HasRawSource(TableExpressionBase table) => table switch
    {
        FromSqlExpression => true,
        SelectExpression select => select.Tables.Any(HasRawSource)
            || select.Projection.Any(p => HasRawProjection(p.Expression)),
        JoinExpressionBase join => HasRawSource(join.Table),
        SetOperationBase set => HasRawSource(set.Source1) || HasRawSource(set.Source2),
        _ => false
    };

    // A projected scalar subquery is not a table in the enclosing SELECT.
    // FirstOrDefault can also wrap that subquery in COALESCE.
    private static bool HasRawProjection(SqlExpression expression) => expression switch
    {
        ScalarSubqueryExpression scalar => HasRawSource(scalar.Subquery),
        SqlFunctionExpression { Name: "COALESCE", Arguments: { } args } => args.Any(HasRawProjection),
        CaseExpression conditional => conditional.WhenClauses.Any(c => HasRawProjection(c.Result))
            || conditional.ElseResult != null && HasRawProjection(conditional.ElseResult),
        _ => false
    };

    // Retrying execution strategies fill EF's buffer before running the
    // shaper. Validate the original reader there, before a getter can
    // coerce the value. Leave reads of the already typed buffer alone.
#pragma warning disable EF9100, EF9101
    protected override Expression VisitExtension(Expression node)
    {
        if (!buffering || node is not LiftableConstantExpression
            { OriginalExpression.Value: ReaderColumn[] columns } lifted) return node;

        var guard = new RawSqlReads(detailedErrors, false);
        var validated = new ReaderColumn?[columns.Length];
        for (var i = 0; i < columns.Length; i++)
        {
            if (columns[i] is not { } column) continue;
            var read = guard.VisitAndConvert(column.GetFieldValueExpression, nameof(VisitExtension));
            validated[i] = ReaderColumn.Create(column.Type, column.IsNullable, column.Name, column.Property, read);
        }

        return new LiftableConstantExpression(validated,
            guard.VisitAndConvert(lifted.ResolverExpression, nameof(VisitExtension)), lifted.VariableName, lifted.Type);
    }
#pragma warning restore EF9100, EF9101

    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        if (!buffering && node.Object?.Type == typeof(DbDataReader) && node.Arguments is [var ordinal]
            && ordinal.Type == typeof(int) && node.Type != typeof(object)
            && node.Method.Name.StartsWith("Get", StringComparison.Ordinal))
        {
            var check = Expression.Call(typeof(RawSqlReads), nameof(Check), null,
                node.Object, ordinal, Expression.Constant(node.Type, typeof(Type)), Expression.Constant(detailedErrors));
            return Expression.Block(check, node);
        }
        return base.VisitMethodCall(node);
    }

    private static void Check(DbDataReader reader, int ordinal, Type expected, bool detailed)
    {
        if (reader.IsDBNull(ordinal))
        {
            // EF recognizes NullReferenceException as a required property
            // read from NULL, even on drivers returning null instead of DBNull.
            var message = $"Column '{reader.GetName(ordinal)}' contains NULL.";
            if (detailed) throw new NullReferenceException(message);
            throw new InvalidCastException(message);
        }
        var actual = reader.GetFieldType(ordinal);
        if (actual == typeof(object)) actual = reader.GetValue(ordinal).GetType();
        if (actual == expected) return;
        if (actual == typeof(long) && Type.GetTypeCode(expected) is TypeCode.Int16 or TypeCode.Int32 or TypeCode.Byte
            or TypeCode.Boolean or TypeCode.SByte or TypeCode.UInt16 or TypeCode.UInt32) return;
        if (actual == typeof(double) && expected == typeof(float)) return;
        if (actual == typeof(string) && expected == typeof(char)) return;
        throw new InvalidCastException($"Column '{reader.GetName(ordinal)}' returned {actual.Name}, expected {expected.Name}.");
    }
}
