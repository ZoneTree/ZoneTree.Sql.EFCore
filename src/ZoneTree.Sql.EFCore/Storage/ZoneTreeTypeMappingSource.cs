using Microsoft.EntityFrameworkCore.Storage.Json;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace ZoneTree.Sql.EFCore;

internal sealed class ZoneTreeTypeMappingSource(TypeMappingSourceDependencies dependencies,
    RelationalTypeMappingSourceDependencies relational) : RelationalTypeMappingSource(dependencies, relational)
{
    private static readonly Dictionary<Type, RelationalTypeMapping> Types = new()
    {
        [typeof(JsonTypePlaceholder)] = new ZoneTreeJsonMapping(),
        [typeof(int)] = new IntTypeMapping("INTEGER"),
        [typeof(long)] = new LongTypeMapping("INTEGER"),
        [typeof(short)] = new ShortTypeMapping("INTEGER"),
        [typeof(byte)] = new ByteTypeMapping("INTEGER"),
        [typeof(sbyte)] = new SByteTypeMapping("INTEGER"),
        [typeof(ushort)] = new UShortTypeMapping("INTEGER"),
        [typeof(uint)] = new UIntTypeMapping("INTEGER"),
        [typeof(ulong)] = Converted(new DecimalTypeMapping("DECIMAL(20,0)"),
            new ValueConverter<ulong, decimal>(v => v, v => checked((ulong)v))),
        [typeof(bool)] = new BoolTypeMapping("BOOLEAN"),
        [typeof(decimal)] = new DecimalTypeMapping("DECIMAL"),
        [typeof(double)] = new DoubleTypeMapping("REAL"),
        [typeof(float)] = new SinglePrecision(),
        [typeof(string)] = new StringTypeMapping("TEXT", DbType.String),
        [typeof(char)] = new CharTypeMapping("TEXT"),
        [typeof(byte[])] = new Blob(),
        [typeof(Guid)] = new GuidTypeMapping("UUID"),
        [typeof(DateTime)] = new Timestamp(),
        [typeof(DateOnly)] = new Date(),
        [typeof(TimeOnly)] = new Time(),
        [typeof(TimeSpan)] = Converted(new LongTypeMapping("INTEGER"), new TimeSpanToTicksConverter()),
        [typeof(DateTimeOffset)] = Converted(new StringTypeMapping("TEXT", DbType.String),
            new DateTimeOffsetToStringConverter())
    };

    // Provide the closed generic JSON adapter up front. Asking EF to create
    // it reflectively during provider initialization fails under Native AOT.
    private static RelationalTypeMapping Converted<TModel, TProvider>(RelationalTypeMapping mapping,
        ValueConverter<TModel, TProvider> converter)
        => (RelationalTypeMapping)mapping.WithComposedConverter(converter,
            jsonValueReaderWriter: new JsonConvertedValueReaderWriter<TModel, TProvider>(
                (JsonValueReaderWriter<TProvider>)mapping.JsonValueReaderWriter!, converter));

    protected override RelationalTypeMapping? FindMapping(in RelationalTypeMappingInfo info)
    {
        var plugin = base.FindMapping(info);
        if (plugin != null) return plugin;

        var type = info.ClrType ?? info.StoreTypeNameBase?.ToUpperInvariant() switch
        {
            "INTEGER" or "INT" or "BIGINT" => typeof(long),
            "TEXT" or "JSON" or "VARCHAR" => typeof(string),
            "BLOB" => typeof(byte[]),
            "REAL" or "DOUBLE" => typeof(double),
            "BOOLEAN" or "BOOL" => typeof(bool),
            "DATE" => typeof(DateOnly),
            "TIME" => typeof(TimeOnly),
            "TIMESTAMP" or "DATETIME" => typeof(DateTime),
            "UUID" => typeof(Guid),
            "DECIMAL" or "NUMERIC" => typeof(decimal),
            _ => null
        };
        if (type == null || !Types.TryGetValue(type, out var mapping)
            || (type == typeof(byte[]) && info.ElementTypeMapping != null)) return null;

        if (type == typeof(decimal) && info.Precision is { } precision && info.StoreTypeName == null)
            return new DecimalTypeMapping($"DECIMAL({precision},{info.Scale ?? 0})",
                precision: precision, scale: info.Scale ?? 0);

        return mapping.WithTypeMappingInfo(info);
    }

    private sealed class SinglePrecision : FloatTypeMapping
    {
        public SinglePrecision() : base("REAL") { }
        private SinglePrecision(RelationalTypeMappingParameters p) : base(p) { }
        protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters p) => new SinglePrecision(p);

        // REAL stores a widened Single. Its shortest Single literal can
        // parse as a different Double and miss equality or index lookups.
        protected override string GenerateNonNullSqlLiteral(object value)
            => DoubleTypeMapping.Default.GenerateProviderValueSqlLiteral(value);
    }

    private sealed class Blob : ByteArrayTypeMapping
    {
        public Blob() : base("BLOB") { }
        private Blob(RelationalTypeMappingParameters p) : base(p) { }
        protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters p) => new Blob(p);
        protected override string GenerateNonNullSqlLiteral(object value) => $"X'{Convert.ToHexString((byte[])value)}'";
    }

    private sealed class Timestamp : DateTimeTypeMapping
    {
        public Timestamp() : base("TIMESTAMP") { }
        private Timestamp(RelationalTypeMappingParameters p) : base(p) { }
        protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters p) => new Timestamp(p);
        protected override string SqlLiteralFormatString => "'{0:yyyy-MM-dd HH:mm:ss.fffffff}'";
    }

    private sealed class Date : DateOnlyTypeMapping
    {
        public Date() : base("DATE") { }
        private Date(RelationalTypeMappingParameters p) : base(p) { }
        protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters p) => new Date(p);
        protected override string SqlLiteralFormatString => "'{0:yyyy-MM-dd}'";
    }

    private sealed class Time : TimeOnlyTypeMapping
    {
        public Time() : base("TIME") { }
        private Time(RelationalTypeMappingParameters p) : base(p) { }
        protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters p) => new Time(p);
        protected override string GenerateNonNullSqlLiteral(object value)
            => FormattableString.Invariant($"'{value:HH:mm:ss.fffffff}'");
    }
}
