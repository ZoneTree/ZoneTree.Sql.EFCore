using System.Linq.Expressions;
using System.Reflection;
using System.Text;
#if NET11_0_OR_GREATER
using JsonBase = Microsoft.EntityFrameworkCore.Storage.StructuralJsonTypeMapping;
#else
using JsonBase = Microsoft.EntityFrameworkCore.Storage.JsonTypeMapping;
#endif

namespace ZoneTree.Sql.EFCore;

internal sealed class ZoneTreeJsonMapping : JsonBase
{
    public ZoneTreeJsonMapping() : base("JSON", typeof(JsonTypePlaceholder), System.Data.DbType.String) { }
    private ZoneTreeJsonMapping(RelationalTypeMappingParameters parameters) : base(parameters) { }
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters) => new ZoneTreeJsonMapping(parameters);

    public override MethodInfo GetDataReaderMethod()
        => typeof(DbDataReader).GetMethod(nameof(DbDataReader.GetString), [typeof(int)])!;

    public override Expression CustomizeDataReaderExpression(Expression expression)
        => Expression.Call(typeof(ZoneTreeJsonMapping), nameof(Stream), null, expression);

    public static MemoryStream Stream(string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        return new MemoryStream(bytes, 0, bytes.Length, writable: false, publiclyVisible: true);
    }

    protected override string GenerateNonNullSqlLiteral(object value)
        => "'" + ((string)value).Replace("'", "''") + "'";
}
