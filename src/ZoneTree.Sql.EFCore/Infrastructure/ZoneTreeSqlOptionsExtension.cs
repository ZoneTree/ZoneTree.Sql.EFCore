namespace ZoneTree.Sql.EFCore;

public sealed class ZoneTreeSqlOptionsExtension : RelationalOptionsExtension
{
    private DbContextOptionsExtensionInfo? _info;
    internal DbProviderFactory Factory { get; private set; } = ZoneTreeSqlFactory.Instance;
    internal bool IsServer => Factory != ZoneTreeSqlFactory.Instance;
    internal bool NativeQueries { get; private set; } = true;
    internal Func<DbConnection, string, TimeSpan, NativeReader> Reader { get; private set; } = static (c, s, t) => new EmbeddedReader(c, s, t);

    public ZoneTreeSqlOptionsExtension() { }

    private ZoneTreeSqlOptionsExtension(ZoneTreeSqlOptionsExtension source) : base(source)
    {
        Factory = source.Factory;
        Reader = source.Reader;
        NativeQueries = source.NativeQueries;
    }

    protected override RelationalOptionsExtension Clone() => new ZoneTreeSqlOptionsExtension(this);
    public override DbContextOptionsExtensionInfo Info => _info ??= new ExtensionInfo(this);
    public override void ApplyServices(IServiceCollection services) => services.AddEntityFrameworkZoneTreeSql();

    public override RelationalOptionsExtension WithMigrationsHistoryTableSchema(string? migrationsHistoryTableSchema)
        => migrationsHistoryTableSchema == null
            ? base.WithMigrationsHistoryTableSchema(null)
            : throw new NotSupportedException("ZoneTree.Sql has no schemas.");

    internal ZoneTreeSqlOptionsExtension WithNativeQueries(bool enabled)
        => new(this) { NativeQueries = enabled };

    internal static DbContextOptionsBuilder Configure(DbContextOptionsBuilder builder, DbProviderFactory factory,
        string? connectionString, DbConnection? connection, bool ownsConnection, Action<ZoneTreeSqlDbContextOptionsBuilder>? configure,
        Func<DbConnection, string, TimeSpan, NativeReader>? reader = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var existing = builder.Options.FindExtension<ZoneTreeSqlOptionsExtension>() ?? new();
        var extension = (ZoneTreeSqlOptionsExtension)existing.WithConnection(connection, ownsConnection)
            .WithConnectionString(connectionString);
        extension.Factory = factory;
        extension.Reader = reader ?? (static (c, s, t) => new EmbeddedReader(c, s, t));
        ((IDbContextOptionsBuilderInfrastructure)builder).AddOrUpdateExtension(extension);
        configure?.Invoke(new ZoneTreeSqlDbContextOptionsBuilder(builder));
        return builder;
    }

    private sealed class ExtensionInfo(ZoneTreeSqlOptionsExtension extension) : RelationalExtensionInfo(extension)
    {
        public override bool IsDatabaseProvider => true;
        public override bool ShouldUseSameServiceProvider(DbContextOptionsExtensionInfo other)
            => other is ExtensionInfo;

        public override void PopulateDebugInfo(IDictionary<string, string> debugInfo)
            => debugInfo["ZoneTree.Sql"] = "1";
    }
}

public sealed class ZoneTreeSqlDbContextOptionsBuilder(DbContextOptionsBuilder builder)
    : RelationalDbContextOptionsBuilder<ZoneTreeSqlDbContextOptionsBuilder, ZoneTreeSqlOptionsExtension>(builder)
{
    /// <summary>Use the driver's standard DbCommand path when disabled.</summary>
    public ZoneTreeSqlDbContextOptionsBuilder UseNativeQueries(bool enabled = true)
        => WithOption(e => e.WithNativeQueries(enabled));

    /// <summary>
    /// Opt in to retrying a complete, replayable operation on a write conflict,
    /// lock timeout or schema conflict. Connection loss can have an unknown outcome.
    /// </summary>
    public ZoneTreeSqlDbContextOptionsBuilder EnableConflictRetries(int maxRetryCount = 3, TimeSpan? maxRetryDelay = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxRetryCount);
        var delay = maxRetryDelay ?? TimeSpan.FromSeconds(2);
        ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero);
        return ExecutionStrategy(d => new ConflictStrategy(d, maxRetryCount, delay));
    }

    private sealed class ConflictStrategy(ExecutionStrategyDependencies dependencies, int count, TimeSpan delay)
        : Microsoft.EntityFrameworkCore.Storage.ExecutionStrategy(dependencies, count, delay)
    {
        protected override bool ShouldRetryOn(Exception exception)
            => exception is ZoneTreeSqlException
                { Code: ZoneTreeSqlErrorCode.Busy or ZoneTreeSqlErrorCode.Locked or ZoneTreeSqlErrorCode.Schema };
    }
}
