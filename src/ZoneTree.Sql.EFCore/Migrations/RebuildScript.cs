using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore.Migrations.Internal;
using ZoneTree.Sql.Parsing;

namespace ZoneTree.Sql.EFCore;

// EF supplies the migration range to IMigrator, but only one migration's
// operations to IMigrationsSqlGenerator. Keep the range scoped to this call.
// Repeat IMigrator's trimming and Native AOT annotations, which ILC requires
// every implementation to match.
#pragma warning disable EF1001
internal sealed class ZoneTreeMigrator(Migrator inner, IMigrationsSqlGenerator generator) : IMigrator
{
    private const string Trimming = "Migration generation currently isn't compatible with trimming";
    private const string NativeAot = "Migrations operations are not supported with NativeAOT";

    [RequiresUnreferencedCode(Trimming), RequiresDynamicCode(NativeAot)]
    public void Migrate(string? targetMigration = null) => inner.Migrate(targetMigration);

    [RequiresUnreferencedCode(Trimming), RequiresDynamicCode(NativeAot)]
    public Task MigrateAsync(string? targetMigration = null, CancellationToken cancellationToken = default)
        => inner.MigrateAsync(targetMigration, cancellationToken);

    [RequiresDynamicCode(NativeAot)]
    public bool HasPendingModelChanges() => inner.HasPendingModelChanges();

    [RequiresUnreferencedCode(Trimming), RequiresDynamicCode(NativeAot)]
    public string GenerateScript(string? fromMigration = null, string? toMigration = null,
        MigrationsSqlGenerationOptions options = MigrationsSqlGenerationOptions.Default)
    {
        if (generator is not ZoneTreeMigrationsSqlGenerator provider)
            return inner.GenerateScript(fromMigration, toMigration, options);

        var previous = provider.Script;
        using var script = new RebuildScript(() =>
            string.IsNullOrEmpty(fromMigration) || fromMigration == Migration.InitialDatabase
                ? "" : GenerateScript(null, fromMigration));
        provider.Script = script;
        try { return inner.GenerateScript(fromMigration, toMigration, options); }
        finally { provider.Script = previous; }
    }
}
#pragma warning restore EF1001

// Only rebuilds need an offline catalog. Replay schema statements in a private
// empty store. Never run migration data changes, PRAGMAs or administrative SQL.
internal sealed class RebuildScript(Func<string> prefix) : IDisposable
{
    private readonly List<string> _pending = [];
    private ZoneTreeSqlConnection? _schema;

    public IReadOnlyList<MigrationCommand> Expand(IReadOnlyList<MigrationCommand> commands)
    {
        var result = new List<MigrationCommand>();
        foreach (var command in commands)
        {
            if (command is not RebuildCommand rebuild)
            {
                _pending.Add(command.CommandText);
                result.Add(command);
                continue;
            }

            if (_schema == null)
            {
                _schema = new ZoneTreeSqlConnection("Data Source=:memory:");
                _schema.Open();
                ApplySchema(prefix());
            }
            foreach (var sql in _pending) ApplySchema(sql);
            _pending.Clear();

            var catalog = new List<RebuildCommand.Entry>();
            using var query = _schema.CreateCommand();
            query.CommandText = RebuildCommand.CatalogSql;
            using (var reader = query.ExecuteReader())
                while (reader.Read()) catalog.Add(RebuildCommand.Entry.Read(reader));

            var plan = rebuild.Plan(catalog);
            result.Add(rebuild.Command(Guard(plan.Tables)));
            if (plan.Defer) result.Add(rebuild.Command(RebuildCommand.DeferOn));
            foreach (var sql in plan.Statements)
            {
                _pending.Add(sql);
                result.Add(rebuild.Command(sql));
            }
            if (plan.Defer) result.Add(rebuild.Command(RebuildCommand.DeferOff));
        }
        return result;
    }

    private void ApplySchema(string sql)
    {
        foreach (var statement in SqlParser.Parse(sql))
        {
            if (statement is not (CreateTableStatement or CreateIndexStatement or CreateViewStatement
                or CreateTriggerStatement or AlterTableStatement or DropStatement)) continue;
            using var command = _schema!.CreateCommand();
            if (statement is CreateTableStatement { AsSelect: not null } create)
            {
                // A previous rebuild's backup only needs a matching DROP in
                // this catalog. Never evaluate arbitrary SELECTs at design time.
                if (!create.Name.Name.StartsWith("__ef_backup_", StringComparison.Ordinal))
                    throw new NotSupportedException("A rebuild script cannot infer a table created with AS SELECT.");
                command.CommandText = $"CREATE TABLE {sql[create.Name.Start..create.Name.End]} (placeholder INTEGER)";
            }
            else command.CommandText = sql[statement.Start..statement.End];
            command.ExecuteNonQuery();
        }
    }

    // Reject drift before any destructive DDL. Include potential incoming
    // references even when the referencing table is absent from the model.
    private string Guard(HashSet<string> tables)
    {
        static string Literal(string value) => "'" + value.Replace("'", "''") + "'";
        var owners = string.Join(", ", tables.Select(n => $"lower({Literal(n)})"));
        var mentions = string.Join(" OR ", tables.Select(n =>
        {
            // Escaped quotes can split an identifier in stored CREATE SQL.
            var part = n.Split('"', '`', ']', '\'').MaxBy(p => p.Length)!;
            return $"instr(lower(sql), lower({Literal(part)})) > 0";
        }));
        var filter = $"""
            (sql IS NOT NULL AND (lower(tbl_name) IN ({owners})
                OR ((type IN ('trigger','view') OR (type = 'table' AND instr(lower(sql), 'references') > 0))
                    AND ({mentions}))))
            """;
        using var query = _schema!.CreateCommand();
        query.CommandText = $"SELECT sql FROM sqlite_master WHERE {filter}";
        var expected = new List<string>();
        using (var reader = query.ExecuteReader())
            while (reader.Read()) expected.Add(Literal(reader.GetString(0)));

        return $"""
            CREATE TABLE "__ef_rebuild_guard" ("Unexpected schema before rebuild" INTEGER NOT NULL);
            INSERT OR ROLLBACK INTO "__ef_rebuild_guard" SELECT NULL
            WHERE EXISTS (SELECT 1 FROM sqlite_temp_master)
               OR (SELECT COUNT(*) FROM sqlite_master WHERE {filter}) <> {expected.Count}
               OR EXISTS (SELECT 1 FROM sqlite_master WHERE {filter} AND sql NOT IN ({string.Join(", ", expected)}));
            DROP TABLE "__ef_rebuild_guard";
            """;
    }

    public void Dispose() => _schema?.Dispose();
}
