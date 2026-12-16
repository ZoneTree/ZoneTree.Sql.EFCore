namespace ZoneTree.Sql.EFCore;

internal sealed class ZoneTreeHistoryRepository(HistoryRepositoryDependencies dependencies)
    : HistoryRepository(dependencies)
{
    protected override string ExistsSql =>
        "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = " +
        Dependencies.TypeMappingSource.GetMapping(typeof(string)).GenerateSqlLiteral(TableName);

    protected override bool InterpretExistsResult(object? value) => Convert.ToInt64(value) != 0;

    public override string GetCreateIfNotExistsScript()
    {
        var sql = GetCreateScript();
        const string prefix = "CREATE TABLE";
        return sql.Insert(sql.IndexOf(prefix, StringComparison.Ordinal) + prefix.Length, " IF NOT EXISTS");
    }

    private static NotSupportedException ConditionalScript()
        => new("ZoneTree.Sql has no procedural IF. Generate a script for a specific migration range.");
    public override string GetBeginIfExistsScript(string migrationId) => throw ConditionalScript();
    public override string GetBeginIfNotExistsScript(string migrationId) => throw ConditionalScript();
    public override string GetEndIfScript() => throw ConditionalScript();

    // All migrators write the same key inside their migration transaction.
    // Serializable conflict detection prevents two from committing the same migration.
    private const string Claim = """
        CREATE TABLE IF NOT EXISTS "__EFMigrationsLock" ("Id" INTEGER PRIMARY KEY, "Revision" INTEGER NOT NULL);
        INSERT INTO "__EFMigrationsLock" VALUES (1, 1)
        ON CONFLICT ("Id") DO UPDATE SET "Revision" = "Revision" + 1;
        """;
    private RelationalCommandParameterObject Parameters => new(Dependencies.Connection, null, null,
        Dependencies.CurrentContext.Context, Dependencies.CommandLogger);

    public override LockReleaseBehavior LockReleaseBehavior => LockReleaseBehavior.Transaction;

    public override IMigrationsDatabaseLock AcquireDatabaseLock()
    {
        Dependencies.RawSqlCommandBuilder.Build(Claim).ExecuteNonQuery(Parameters);
        return new TransactionLock(this);
    }

    public override async Task<IMigrationsDatabaseLock> AcquireDatabaseLockAsync(CancellationToken cancellationToken = default)
    {
        await Dependencies.RawSqlCommandBuilder.Build(Claim).ExecuteNonQueryAsync(Parameters, cancellationToken)
            .ConfigureAwait(false);
        return new TransactionLock(this);
    }

    private sealed class TransactionLock(IHistoryRepository repository) : IMigrationsDatabaseLock
    {
        IHistoryRepository IMigrationsDatabaseLock.HistoryRepository => repository;
        public void Dispose() { }
        public ValueTask DisposeAsync() => default;
    }
}
