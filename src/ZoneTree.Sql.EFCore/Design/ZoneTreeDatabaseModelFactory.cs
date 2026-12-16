using Microsoft.EntityFrameworkCore.Scaffolding;
using Microsoft.EntityFrameworkCore.Scaffolding.Metadata;
using ZoneTree.Sql.Parsing;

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
            var definitions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var indexes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var triggers = new List<(string Table, string Name)>();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT name, type, tbl_name, sql FROM sqlite_master ORDER BY name";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    var name = reader.GetString(0);
                    var type = reader.GetString(1);
                    if (type == "trigger")
                    {
                        triggers.Add((reader.GetString(2), name));
                        continue;
                    }
                    if (type == "index")
                    {
                        if (!reader.IsDBNull(3)) indexes[name] = reader.GetString(3);
                        continue;
                    }
                    if (name.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase) ||
                        name is "__EFMigrationsHistory" or "__EFMigrationsLock" ||
                        filter.Count > 0 && !filter.Contains(name)) continue;
                    DatabaseTable table = type == "view" ? new DatabaseView() : new DatabaseTable();
                    table.Database = model;
                    table.Name = name;
                    if (!reader.IsDBNull(3)) definitions[name] = reader.GetString(3);
                    tables.Add(name, table);
                    model.Tables.Add(table);
                }
            }

            foreach (var (name, trigger) in triggers)
                if (tables.TryGetValue(name, out var owner)) owner.Triggers.Add(new DatabaseTrigger { Name = trigger });
            foreach (var table in model.Tables)
            {
                if (table is DatabaseView view) ReadView(connection, view);
                else
                {
                    ReadColumns(connection, table);
                    if (definitions.TryGetValue(table.Name, out var sql)) ReadDefinition(table, sql);
                }
            }
            foreach (var table in model.Tables)
            {
                if (table is DatabaseView) continue;
                ReadIndexes(connection, table, indexes);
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

    private static void ReadView(DbConnection connection, DatabaseView view)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM \"" + view.Name.Replace("\"", "\"\"") + "\" LIMIT 0";
        using var reader = command.ExecuteReader();
        for (int i = 0; i < reader.FieldCount; ++i)
            view.Columns.Add(new DatabaseColumn
            {
                Table = view, Name = reader.GetName(i), StoreType = reader.GetDataTypeName(i), IsNullable = true
            });
    }

    private static void ReadDefinition(DatabaseTable table, string sql)
    {
        if (SqlParser.ParseOne(sql) is not CreateTableStatement definition) return;
        foreach (var item in definition.Columns)
        {
            var column = Column(table, item.Name);
            foreach (var constraint in item.Constraints)
            {
                if (constraint.Kind == ColumnConstraintKind.Collate) column.Collation = constraint.Collation;
                if (constraint.Kind != ColumnConstraintKind.Generated) continue;
                var expression = constraint.Expression;
                column.ComputedColumnSql = sql[expression.Start..expression.End];
                column.IsStored = constraint.Stored;
                column.ValueGenerated = ValueGenerated.OnAddOrUpdate;
            }
        }
    }

    private static void ReadIndexes(DbConnection connection, DatabaseTable table, Dictionary<string, string> definitions)
    {
        var indexes = Rows(connection, "index_list", table.Name)
            .Select(r => (Name: r.GetString(1), Unique: r.GetBoolean(2), Auto: r.GetString(3) == "u", Partial: r.GetBoolean(4)))
            .ToList();
        foreach (var item in indexes)
        {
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
                if (definitions.TryGetValue(item.Name, out var sql) && SqlParser.ParseOne(sql) is CreateIndexStatement ddl)
                {
                    if (ddl.Where is { } where) index.Filter = sql[where.Start..where.End];
                    foreach (var column in ddl.Columns) index.IsDescending.Add(column.Descending);
                }
                if (item.Partial && string.IsNullOrWhiteSpace(index.Filter)) continue;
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
