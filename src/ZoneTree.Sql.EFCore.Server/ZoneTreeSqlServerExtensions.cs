using ZoneTree.Sql.Client;
using ZoneTree.Sql.EFCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Microsoft.EntityFrameworkCore;

public static class ZoneTreeSqlServerDbContextOptionsExtensions
{
    public static DbContextOptionsBuilder UseZoneTreeSqlServer(this DbContextOptionsBuilder builder,
        string connectionString, Action<ZoneTreeSqlDbContextOptionsBuilder>? configure = null)
        => ZoneTreeSqlOptionsExtension.Configure(builder, ZoneTreeSqlClientFactory.Instance,
            connectionString, null, false, configure, static (c, s, t) => new ServerReader(c, s, t));

    public static DbContextOptionsBuilder<T> UseZoneTreeSqlServer<T>(this DbContextOptionsBuilder<T> builder,
        string connectionString, Action<ZoneTreeSqlDbContextOptionsBuilder>? configure = null) where T : DbContext
        => (DbContextOptionsBuilder<T>)UseZoneTreeSqlServer((DbContextOptionsBuilder)builder, connectionString, configure);

    public static DbContextOptionsBuilder UseZoneTreeSqlServer(this DbContextOptionsBuilder builder,
        ZoneTreeSqlClientConnection connection, Action<ZoneTreeSqlDbContextOptionsBuilder>? configure = null,
        bool contextOwnsConnection = false)
        => ZoneTreeSqlOptionsExtension.Configure(builder, ZoneTreeSqlClientFactory.Instance,
            null, connection ?? throw new ArgumentNullException(nameof(connection)), contextOwnsConnection, configure, static (c, s, t) => new ServerReader(c, s, t));

    public static DbContextOptionsBuilder<T> UseZoneTreeSqlServer<T>(this DbContextOptionsBuilder<T> builder,
        ZoneTreeSqlClientConnection connection, Action<ZoneTreeSqlDbContextOptionsBuilder>? configure = null,
        bool contextOwnsConnection = false) where T : DbContext
        => (DbContextOptionsBuilder<T>)UseZoneTreeSqlServer((DbContextOptionsBuilder)builder, connection, configure, contextOwnsConnection);
}
