using ZoneTree.Sql;

namespace Microsoft.EntityFrameworkCore;

public static class ZoneTreeSqlDbContextOptionsExtensions
{
    public static DbContextOptionsBuilder UseZoneTreeSql(this DbContextOptionsBuilder builder,
        string connectionString, Action<ZoneTreeSqlDbContextOptionsBuilder>? configure = null)
        => ZoneTreeSqlOptionsExtension.Configure(builder, ZoneTreeSqlFactory.Instance,
            connectionString, null, false, configure);

    public static DbContextOptionsBuilder<T> UseZoneTreeSql<T>(this DbContextOptionsBuilder<T> builder,
        string connectionString, Action<ZoneTreeSqlDbContextOptionsBuilder>? configure = null) where T : DbContext
        => (DbContextOptionsBuilder<T>)UseZoneTreeSql((DbContextOptionsBuilder)builder, connectionString, configure);

    public static DbContextOptionsBuilder UseZoneTreeSql(this DbContextOptionsBuilder builder,
        ZoneTreeSqlConnection connection, Action<ZoneTreeSqlDbContextOptionsBuilder>? configure = null,
        bool contextOwnsConnection = false)
        => ZoneTreeSqlOptionsExtension.Configure(builder, ZoneTreeSqlFactory.Instance,
            null, connection ?? throw new ArgumentNullException(nameof(connection)), contextOwnsConnection, configure);

    public static DbContextOptionsBuilder<T> UseZoneTreeSql<T>(this DbContextOptionsBuilder<T> builder,
        ZoneTreeSqlConnection connection, Action<ZoneTreeSqlDbContextOptionsBuilder>? configure = null,
        bool contextOwnsConnection = false) where T : DbContext
        => (DbContextOptionsBuilder<T>)UseZoneTreeSql((DbContextOptionsBuilder)builder, connection, configure, contextOwnsConnection);

    public static bool IsZoneTreeSql(this DatabaseFacade database)
        => database.ProviderName == typeof(ZoneTreeSqlOptionsExtension).Assembly.GetName().Name;
}
