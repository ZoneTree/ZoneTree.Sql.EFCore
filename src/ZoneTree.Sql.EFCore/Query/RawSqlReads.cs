using System.Linq.Expressions;

namespace ZoneTree.Sql.EFCore;

// The drivers allow coercion in typed accessors, including NULL to false
// and non-numeric text to zero. Raw SQL has no model-checked result schema.
// Guard typed reads inside EF's own nullable branches and diagnostic handlers.
internal sealed class RawSqlReads(bool detailedErrors) : ExpressionVisitor
{
    // Do not rewrite EF's liftable constants or command resolver internals.
    protected override Expression VisitExtension(Expression node) => node;

    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        if (node.Object?.Type == typeof(DbDataReader) && node.Arguments is [var ordinal]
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
