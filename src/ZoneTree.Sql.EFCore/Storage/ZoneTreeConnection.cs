namespace ZoneTree.Sql.EFCore;

internal sealed class ZoneTreeConnection(RelationalConnectionDependencies dependencies)
    : RelationalConnection(dependencies)
{
    internal ZoneTreeSqlOptionsExtension Options { get; } =
        dependencies.ContextOptions.FindExtension<ZoneTreeSqlOptionsExtension>()!;

    protected override DbConnection CreateDbConnection()
    {
        var connection = Options.Factory.CreateConnection()!;
        connection.ConnectionString = GetValidatedConnectionString();
        return connection;
    }

    // An owned in-memory store only lives while its connection is open.
    // EF closes after each command, so keep the store until context disposal/reset.
    private bool _resetting;
    private string? _lastSettings;
    private bool _memory;

    private bool KeepAlive
    {
        get
        {
            if (_resetting || Options.Connection != null || Options.IsServer) return false;
            if (_lastSettings != ConnectionString)
            {
                _lastSettings = ConnectionString;
                _memory = IsMemory(new ZoneTreeSqlConnectionStringBuilder(ConnectionString));
            }
            return _memory;
        }
    }

    protected override void ResetState(bool disposeDbConnection)
    {
        _resetting = true;
        try { base.ResetState(disposeDbConnection); }
        finally { _resetting = false; }
    }

    protected override async ValueTask ResetStateAsync(bool disposeDbConnection)
    {
        _resetting = true;
        try { await base.ResetStateAsync(disposeDbConnection).ConfigureAwait(false); }
        finally { _resetting = false; }
    }

    internal static bool IsMemory(ZoneTreeSqlConnectionStringBuilder builder)
        => builder.DataSource == ":memory:" || builder.Mode == ZoneTreeSqlOpenMode.Memory;

    protected override void CloseDbConnection()
    {
        if (!KeepAlive) base.CloseDbConnection();
    }

    protected override Task CloseDbConnectionAsync()
        => KeepAlive ? Task.CompletedTask : base.CloseDbConnectionAsync();
}
