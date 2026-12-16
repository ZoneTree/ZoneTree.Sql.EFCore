using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace ZoneTree.Sql.EFCore;

// The catalog read and every step of the swap must use the same transaction.
// Keep all execution state local so an EF execution strategy can retry safely.
internal sealed partial class RebuildCommand : MigrationCommand
{
    internal const string CatalogSql = """
        SELECT type, name, tbl_name, sql FROM sqlite_master
        UNION ALL SELECT 'temporary', name, tbl_name, sql FROM sqlite_temp_master
        """;

    internal sealed record Entry(string Type, string Name, string Owner, string? Sql)
    {
        public static Entry Read(DbDataReader row) => new(row.GetString(0), row.GetString(1),
            row.GetString(2), row.IsDBNull(3) ? null : row.GetString(3));
    }

    private readonly MigrationsSqlGeneratorDependencies _dependencies;
    private readonly ITable _model;
    private readonly List<MigrationOperation> _changes;
    private readonly IReadOnlyList<MigrationCommand> _replacement;
    private readonly IRelationalCommand _catalog;

    internal RebuildCommand(MigrationsSqlGeneratorDependencies dependencies, ITable model,
        List<MigrationOperation> changes, IReadOnlyList<MigrationCommand> replacement)
        : this(dependencies, model, changes, replacement,
            dependencies.CommandBuilderFactory.Create().Append(CatalogSql).Build()) { }

    private RebuildCommand(MigrationsSqlGeneratorDependencies dependencies, ITable model,
        List<MigrationOperation> changes, IReadOnlyList<MigrationCommand> replacement, IRelationalCommand catalog)
        : base(catalog, dependencies.CurrentContext.Context, dependencies.Logger)
    {
        _dependencies = dependencies;
        _model = model;
        _changes = changes;
        _replacement = replacement;
        _catalog = catalog;
    }

    internal MigrationCommand Command(string sql)
        => new(Build(sql), _dependencies.CurrentContext.Context, CommandLogger);

    private IRelationalCommand Build(string sql) => _dependencies.CommandBuilderFactory.Create().Append(sql).Build();

    public override int ExecuteNonQuery(IRelationalConnection connection,
        IReadOnlyDictionary<string, object?>? parameterValues = null)
        => Execute(connection, false, default).GetAwaiter().GetResult();

    public override Task<int> ExecuteNonQueryAsync(IRelationalConnection connection,
        IReadOnlyDictionary<string, object?>? parameterValues = null, CancellationToken cancellationToken = default)
        => Execute(connection, true, cancellationToken);

    private async Task<int> Execute(IRelationalConnection connection, bool async, CancellationToken token)
    {
        if (connection.CurrentTransaction == null)
            throw new InvalidOperationException("Rebuilding a table requires a migration transaction.");

        var parameters = new RelationalCommandParameterObject(connection, null, null,
            _dependencies.CurrentContext.Context, CommandLogger, CommandSource.Migrations);
        var catalog = new List<Entry>();
        await using (var reader = async
            ? await _catalog.ExecuteReaderAsync(parameters, token).ConfigureAwait(false)
            : _catalog.ExecuteReader(parameters))
        {
            while (async ? await reader.ReadAsync(token).ConfigureAwait(false) : reader.Read())
                catalog.Add(Entry.Read(reader.DbDataReader));
        }

        var plan = Plan(catalog);
        var defer = plan.Defer && Convert.ToInt32(await Scalar("PRAGMA defer_foreign_keys;").ConfigureAwait(false)) == 0;
        if (defer) await Run(DeferOn, token).ConfigureAwait(false);
        try
        {
            foreach (var sql in plan.Statements)
                await Run(sql, token).ConfigureAwait(false);
            foreach (var child in plan.CheckKeys)
                if (await Scalar($"PRAGMA foreign_key_check({Quote(child)});").ConfigureAwait(false) is string)
                    throw new InvalidOperationException($"Rebuilding '{_model.Name}' left an invalid foreign key in '{child}'.");
        }
        finally
        {
            if (defer) await Run(DeferOff, CancellationToken.None).ConfigureAwait(false);
        }
        return 0;

        Task<int> Run(string sql, CancellationToken cancellation)
        {
            var command = Build(sql);
            return async ? command.ExecuteNonQueryAsync(parameters, cancellation)
                : Task.FromResult(command.ExecuteNonQuery(parameters));
        }

        Task<object?> Scalar(string sql)
        {
            var command = Build(sql);
            return async ? command.ExecuteScalarAsync(parameters, token) : Task.FromResult(command.ExecuteScalar(parameters));
        }
    }
}
