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
            var triggers = new List<(string Table, string Name, string Sql)>();
            var foreignKeys = new Dictionary<string, string?[]>(StringComparer.OrdinalIgnoreCase);
            using (var command = connection.CreateCommand())
            {
                // ZoneTree enumerates views and triggers in creation order.
                // Keep that order for dependent views and same-event triggers.
                command.CommandText = "SELECT name, type, tbl_name, sql FROM sqlite_master";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    var name = reader.GetString(0);
                    var type = reader.GetString(1);
                    if (type == "trigger")
                    {
                        triggers.Add((reader.GetString(2), name, reader.GetString(3)));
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
                    if (table is DatabaseView)
                    {
                        table[SchemaAnnotations.View] = reader.GetString(3);
                    }
                    else if (!reader.IsDBNull(3)) definitions[name] = reader.GetString(3);
                    tables.Add(name, table);
                }
            }

            ViewDependencies.SetOrder(tables.Values.OfType<DatabaseView>());
            foreach (var group in triggers.GroupBy(t => t.Table, StringComparer.OrdinalIgnoreCase))
            {
                if (!tables.TryGetValue(group.Key, out var owner)) continue;
                owner[SchemaAnnotations.Triggers] = string.Join("\n", group.Select(t => t.Sql.TrimEnd(';') + ";"));
                // EF translates DatabaseTrigger into ToTable(). A view must
                // remain mapped only to its view, including INSTEAD OF triggers.
                if (owner is not DatabaseView)
                    foreach (var trigger in group) owner.Triggers.Add(new DatabaseTrigger { Name = trigger.Name });
            }

            foreach (var table in tables.Values.OrderBy(t => t.Name, StringComparer.Ordinal))
            {
                model.Tables.Add(table);
                if (table is DatabaseView view) ReadView(connection, view);
                else
                {
                    ReadColumns(connection, table);
                    ReadIndexes(connection, table, indexes);
                    if (definitions.TryGetValue(table.Name, out var sql))
                        foreignKeys[table.Name] = ReadDefinition(table, sql);
                }
            }
            foreach (var table in model.Tables)
            {
                if (table is DatabaseView) continue;
                ReadRelationships(connection, table, tables, foreignKeys.GetValueOrDefault(table.Name) ?? []);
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

    private static string?[] ReadDefinition(DatabaseTable table, string sql)
    {
        if (SqlParser.ParseOne(sql) is not CreateTableStatement definition) return [];
        foreach (var (name, expression, _) in SchemaAnnotations.Checks(definition, sql))
            table[SchemaAnnotations.Check + name] = expression;
        if (table.PrimaryKey != null)
            table.PrimaryKey.Name = definition.Constraints.FirstOrDefault(c => c.Kind == TableConstraintKind.PrimaryKey)?.Name
                ?? definition.Columns.SelectMany(c => c.Constraints).FirstOrDefault(c => c.Kind == ColumnConstraintKind.PrimaryKey)?.Name;

        // index_list exposes generated index names for UNIQUE constraints.
        // Match the declared names by their ordered columns, independent of
        // the catalog's index enumeration order.
        foreach (var unique in definition.Constraints)
            if (unique is { Kind: TableConstraintKind.Unique, Name: { } name })
                NameUnique(name, unique.Columns.Select(c => (c.Expression as ColumnExpr)?.Column));

        void NameUnique(string name, IEnumerable<string?> columns)
        {
            var match = table.UniqueConstraints.FirstOrDefault(c => c.Name == null &&
                c.Columns.Select(column => column.Name).SequenceEqual(columns, StringComparer.OrdinalIgnoreCase));
            if (match != null) match.Name = name;
        }

        foreach (var item in definition.Columns)
        {
            var column = Column(table, item.Name);
            foreach (var constraint in item.Constraints)
            {
                if (constraint is { Kind: ColumnConstraintKind.Unique, Name: { } name })
                    NameUnique(name, [item.Name]);
                if (constraint.Kind == ColumnConstraintKind.Collate) column.Collation = constraint.Collation;
                if (constraint.Kind != ColumnConstraintKind.Generated) continue;
                var expression = constraint.Expression;
                column.ComputedColumnSql = sql[expression.Start..expression.End];
                column.IsStored = constraint.Stored;
                column.ValueGenerated = ValueGenerated.OnAddOrUpdate;
            }
        }

        // PRAGMA foreign_key_list numbers keys backwards, after collecting
        // inline references followed by table-level constraints.
        return definition.Columns.SelectMany(c => c.Constraints)
            .Where(c => c.Kind == ColumnConstraintKind.References).Select(c => c.Name)
            .Concat(definition.Constraints.Where(c => c.Kind == TableConstraintKind.ForeignKey).Select(c => c.Name))
            .Reverse().ToArray();
    }

    private static void ReadIndexes(DbConnection connection, DatabaseTable table, Dictionary<string, string> definitions)
    {
        var indexes = Rows(connection, "index_list", table.Name)
            .Select(r => (Name: r.GetString(1), Unique: r.GetBoolean(2), Auto: r.GetString(3) == "u"))
            .ToList();
        foreach (var item in indexes)
        {
            var names = Rows(connection, "index_info", item.Name)
                .Select(r => r.GetInt32(1) < 0 || r.IsDBNull(2) ? null : r.GetString(2)).ToList();
            if (item.Auto)
            {
                var constraint = new DatabaseUniqueConstraint { Table = table };
                foreach (var name in names) constraint.Columns.Add(Column(table, name!));
                table.UniqueConstraints.Add(constraint);
                continue;
            }

            if (!definitions.TryGetValue(item.Name, out var sql) || SqlParser.ParseOne(sql) is not CreateIndexStatement ddl)
                throw new NotSupportedException($"Cannot read the definition of index '{item.Name}'.");
            // A property list cannot describe an expression, an implicit rowid,
            // a collation override or covering columns. Preserve the whole index.
            if (names.Contains(null) || ddl.Include is { Count: > 0 } ||
                ddl.Columns.Any(c => c.Collation != null || c.Expression is not ColumnExpr))
            {
                table[SchemaAnnotations.Index + item.Name] = sql;
                continue;
            }

            var index = new DatabaseIndex { Table = table, Name = item.Name, IsUnique = item.Unique };
            if (ddl.Where is { } where) index.Filter = sql[where.Start..where.End];
            foreach (var column in ddl.Columns) index.IsDescending.Add(column.Descending);
            foreach (var name in names) index.Columns.Add(Column(table, name!));
            table.Indexes.Add(index);
        }
    }

    private static void ReadRelationships(DbConnection connection, DatabaseTable table,
        Dictionary<string, DatabaseTable> tables, string?[] constraintNames)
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
                    Name = constraintNames.ElementAtOrDefault(id), Table = table, PrincipalTable = parent,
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
