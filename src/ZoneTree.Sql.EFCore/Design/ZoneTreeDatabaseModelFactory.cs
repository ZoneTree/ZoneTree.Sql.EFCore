using Microsoft.EntityFrameworkCore.Scaffolding;
using Microsoft.EntityFrameworkCore.Scaffolding.Metadata;

namespace ZoneTree.Sql.EFCore;

internal sealed class ZoneTreeDatabaseModelFactory(DbProviderFactory factory) : IDatabaseModelFactory
{
    public DatabaseModel Create(string connectionString, DatabaseModelFactoryOptions options)
    {
        using var connection = factory.CreateConnection()!;
        connection.ConnectionString = connectionString;
        return Create(connection, options);
    }

    public DatabaseModel Create(DbConnection connection, DatabaseModelFactoryOptions options)
    {
        if (options.Schemas.Any()) throw new NotSupportedException("ZoneTree.Sql has no named schemas.");
        var close = connection.State != ConnectionState.Open;
        if (close) connection.Open();
        try
        {
            var model = new DatabaseModel { DatabaseName = connection.Database };
            var filter = options.Tables.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var tables = new Dictionary<string, DatabaseTable>(StringComparer.OrdinalIgnoreCase);
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    var name = reader.GetString(0);
                    if (name.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase) ||
                        name is "__EFMigrationsHistory" or "__EFMigrationsLock" ||
                        filter.Count > 0 && !filter.Contains(name)) continue;
                    var table = new DatabaseTable { Database = model, Name = name };
                    tables.Add(name, table);
                    model.Tables.Add(table);
                }
            }

            foreach (var table in model.Tables) ReadColumns(connection, table);
            foreach (var table in model.Tables)
            {
                ReadIndexes(connection, table);
                ReadRelationships(connection, table, tables);
            }
            return model;
        }
        finally
        {
            if (close) connection.Close();
        }
    }

    private static IEnumerable<DbDataReader> Rows(DbConnection connection, string pragma, string name)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA {pragma}('{name.Replace("'", "''")}')";
        using var reader = command.ExecuteReader();
        while (reader.Read()) yield return reader;
    }

    private static DatabaseColumn Column(DatabaseTable table, string name)
        => table.Columns.Single(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static void ReadColumns(DbConnection connection, DatabaseTable table)
    {
        var key = new SortedDictionary<int, DatabaseColumn>();
        foreach (var row in Rows(connection, "table_info", table.Name))
        {
            var position = row.GetInt32(5);
            var column = new DatabaseColumn
            {
                Table = table, Name = row.GetString(1), StoreType = row.GetString(2),
                IsNullable = position == 0 && !row.GetBoolean(3),
                DefaultValueSql = row.IsDBNull(4) ? null : row.GetString(4)
            };
            table.Columns.Add(column);
            if (position > 0) key.Add(position, column);
        }
        if (key.Count == 0) return;
        table.PrimaryKey = new DatabasePrimaryKey { Table = table };
        foreach (var column in key.Values) table.PrimaryKey.Columns.Add(column);
        if (key.Count == 1 && key[1].StoreType!.Equals("INTEGER", StringComparison.OrdinalIgnoreCase))
            key[1].ValueGenerated = ValueGenerated.OnAdd;
    }

    private static void ReadIndexes(DbConnection connection, DatabaseTable table)
    {
        var indexes = Rows(connection, "index_list", table.Name)
            .Select(r => (Name: r.GetString(1), Unique: r.GetBoolean(2), Auto: r.GetString(3) == "u", Partial: r.GetBoolean(4)))
            .ToList();
        foreach (var item in indexes)
        {
            if (item.Partial) continue;
            var names = Rows(connection, "index_info", item.Name)
                .Select(r => r.IsDBNull(2) ? null : r.GetString(2)).ToList();
            if (names.Contains(null)) continue;
            if (item.Auto)
            {
                var constraint = new DatabaseUniqueConstraint { Table = table };
                foreach (var name in names) constraint.Columns.Add(Column(table, name!));
                table.UniqueConstraints.Add(constraint);
            }
            else
            {
                var index = new DatabaseIndex { Table = table, Name = item.Name, IsUnique = item.Unique };
                foreach (var name in names) index.Columns.Add(Column(table, name!));
                table.Indexes.Add(index);
            }
        }
    }

    private static void ReadRelationships(DbConnection connection, DatabaseTable table,
        Dictionary<string, DatabaseTable> tables)
    {
        var keys = new Dictionary<int, DatabaseForeignKey>();
        foreach (var row in Rows(connection, "foreign_key_list", table.Name))
        {
            if (!tables.TryGetValue(row.GetString(2), out var parent)) continue;
            var id = row.GetInt32(0);
            if (!keys.TryGetValue(id, out var key))
            {
                key = new DatabaseForeignKey
                {
                    Table = table, PrincipalTable = parent,
                    OnDelete = row.GetString(6).ToUpperInvariant() switch
                    {
                        "CASCADE" => ReferentialAction.Cascade,
                        "RESTRICT" => ReferentialAction.Restrict,
                        "SET NULL" => ReferentialAction.SetNull,
                        "SET DEFAULT" => ReferentialAction.SetDefault,
                        _ => ReferentialAction.NoAction
                    }
                };
                keys.Add(id, key);
                table.ForeignKeys.Add(key);
            }
            key.Columns.Add(Column(table, row.GetString(3)));
            key.PrincipalColumns.Add(row.IsDBNull(4)
                ? parent.PrimaryKey!.Columns[row.GetInt32(1)] : Column(parent, row.GetString(4)));
        }
    }
}
