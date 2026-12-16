namespace ZoneTree.Sql.EFCore;

internal sealed class ZoneTreeDatabaseCreator(RelationalDatabaseCreatorDependencies dependencies,
    IRawSqlCommandBuilder commands) : RelationalDatabaseCreator(dependencies)
{
    private ZoneTreeConnection Connection => (ZoneTreeConnection)Dependencies.Connection;
    private const string Tables = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name NOT GLOB 'sqlite_*'";
    private RelationalCommandParameterObject Parameters => new(Connection, null, null,
        Dependencies.CurrentContext.Context, Dependencies.CommandLogger);

    public override bool HasTables() => Convert.ToInt64(commands.Build(Tables).ExecuteScalar(Parameters)) > 0;
    public override async Task<bool> HasTablesAsync(CancellationToken cancellationToken = default)
        => Convert.ToInt64(await commands.Build(Tables).ExecuteScalarAsync(Parameters, cancellationToken)
            .ConfigureAwait(false)) > 0;

    public override bool Exists()
    {
        if (Connection.DbConnection.State == ConnectionState.Open) return true;
        if (Connection.Options.IsServer)
        {
            Create();
            return true;
        }
        var settings = new ZoneTreeSqlConnectionStringBuilder(Connection.ConnectionString);
        if (ZoneTreeConnection.IsMemory(settings)) return true;
        if (!File.Exists(settings.DataSource) && !Directory.Exists(settings.DataSource)) return false;
        settings.Mode = ZoneTreeSqlOpenMode.ReadOnly;
        settings.Pooling = false;
        using var probe = new ZoneTreeSqlConnection(settings.ConnectionString);
        try { probe.Open(); return true; }
        catch (ZoneTreeSqlException e) when (e.Code == ZoneTreeSqlErrorCode.CantOpen) { return false; }
    }

    public override async Task<bool> ExistsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Connection.Options.IsServer) return Exists();
        await CreateAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public override void Create()
    {
        Connection.Open();
        Connection.Close();
    }

    public override async Task CreateAsync(CancellationToken cancellationToken = default)
    {
        await Connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await Connection.CloseAsync().ConfigureAwait(false);
    }

    public override void Delete()
    {
        if (!Connection.Options.IsServer)
        {
            var settings = new ZoneTreeSqlConnectionStringBuilder(Connection.ConnectionString);
            if (settings.DataSource == ":memory:" ||
                settings is { Mode: ZoneTreeSqlOpenMode.Memory, Cache: ZoneTreeSqlCacheMode.Private })
            {
                Connection.DbConnection.Close();
                return;
            }
        }
        throw new NotSupportedException("Only a private in-memory store can be reset. Delete persistent or shared databases explicitly outside EF.");
    }
}
