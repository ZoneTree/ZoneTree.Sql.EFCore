using System.Text;

namespace ZoneTree.Sql.EFCore;

internal sealed class WriteGenerator(UpdateSqlGeneratorDependencies dependencies) : UpdateSqlGenerator(dependencies)
{
    internal void AppendInsertRow(StringBuilder sql, IReadOnlyModificationCommand command,
        IReadOnlyList<IColumnModification> writes, bool first)
    {
        if (first)
        {
            AppendInsertCommandHeader(sql, command.TableName, command.Schema, writes);
            AppendValuesHeader(sql, writes);
        }
        else sql.Append(", ");
        AppendValues(sql, command.TableName, command.Schema, writes);
    }

    internal void AppendGeneratedColumns(StringBuilder sql, IReadOnlyModificationCommand command)
        => AppendReturningClause(sql, command.ColumnModifications.Where(c => c.IsRead).ToArray());

    protected override void AppendUpdateColumnValue(ISqlGenerationHelper helper, IColumnModification column,
        StringBuilder builder, string name, string? schema)
    {
        var path = column.JsonPath?.ToString();
        if (path is null or "$")
        {
            base.AppendUpdateColumnValue(helper, column, builder, name, schema);
            return;
        }
        builder.Append("json_set(");
        helper.DelimitIdentifier(builder, column.ColumnName);
        builder.Append(", '").Append(path.Replace("'", "''")).Append("', ");
        var fragment = column.Property is not { IsPrimitiveCollection: false };
        if (fragment) builder.Append("json(");
        base.AppendUpdateColumnValue(helper, column, builder, name, schema);
        if (fragment) builder.Append(')');
        builder.Append(')');
    }

    public override string GenerateNextSequenceValueOperation(string name, string? schema)
        => throw new NotSupportedException("ZoneTree.Sql does not support sequences.");
}

internal sealed class BatchFactory(ModificationCommandBatchFactoryDependencies dependencies, IDbContextOptions options)
    : IModificationCommandBatchFactory
{
    // One parameterized script per batch. EF owns the transaction across batches.
    private readonly int _size = RelationalOptionsExtension.Extract(options).MaxBatchSize ?? 64;

    public ModificationCommandBatch Create() => new Batch(dependencies, _size);

    private sealed class Batch(ModificationCommandBatchFactoryDependencies dependencies, int size)
        : AffectedCountModificationCommandBatch(dependencies, size)
    {
        private IReadOnlyModificationCommand? _pending;
        private int _statements;
        private List<WriteBoundary>? _boundaries;

        private void BeginStatement()
        {
            if (_statements++ > 0)
                (_boundaries ??= []).Add(new WriteBoundary(SqlBuilder.Length, RelationalCommandBuilder.Parameters.Count));
        }
        private bool _orderedParameters = true;
        private List<IColumnModification>? _writes;

        public override bool TryAddCommand(IReadOnlyModificationCommand command)
        {
            // Each column may need current and original parameter slots.
            if (ModificationCommands.Count > 0 &&
                RelationalCommandBuilder.Parameters.Count + 2 * command.ColumnModifications.Count > 32766)
                return false;
            return base.TryAddCommand(command);
        }

        protected override void AddCommand(IReadOnlyModificationCommand command)
        {
            // ZoneTree processes VALUES in input order, appending one RETURNING
            // row per insert. EF propagates each row to the corresponding entry.
            if (UpdateSqlGenerator is WriteGenerator generator &&
                command is { EntityState: EntityState.Added, StoreStoredProcedure: null } &&
                InsertColumns(command.ColumnModifications) is { } writes)
            {
                if (_pending != null && !SameColumns(_pending, command)) FinishInsert();
                var returning = writes.Count != command.ColumnModifications.Count;
                if (_pending == null) BeginStatement();
                else if (returning) ResultSetMappings[^1] = ResultSetMapping.NotLastInResultSet;
                generator.AppendInsertRow(SqlBuilder, command, writes, _pending == null);
                _pending = command;
                SetRequiresTransaction(ResultSetMappings.Count > 0);
                ResultSetMappings.Add(returning ? ResultSetMapping.LastInResultSet : ResultSetMapping.NoResults);
                AddParameters(command);
                return;
            }
            FinishInsert();
            BeginStatement();
            base.AddCommand(command);
        }

        private IReadOnlyList<IColumnModification>? InsertColumns(IReadOnlyList<IColumnModification> columns)
        {
            var count = 0;
            for (int i = 0; i < columns.Count; i++)
            {
                var column = columns[i];
                if (column.IsWrite == column.IsRead) return null;
                if (column.UseOriginalValueParameter || column.UseCurrentValueParameter != column.IsWrite)
                    _orderedParameters = false;
                if (column.IsWrite) count++;
            }
            if (count == 0) return null; // DEFAULT VALUES has no multi-row form.
            if (count == columns.Count) return columns;
            _writes ??= new(count);
            _writes.Clear();
            for (int i = 0; i < columns.Count; i++)
                if (columns[i].IsWrite) _writes.Add(columns[i]);
            return _writes;
        }

        protected override void AddParameter(IColumnModification column)
        {
            if (column.UseCurrentValueParameter)
                Add(column.ParameterName!, column.UseCurrentValue ? column.Value : null);
            // EF emits IS NULL for a null original concurrency value. There
            // is no placeholder to bind, even when the new value is written.
            if (column.UseOriginalValueParameter && column.OriginalValue is { } original)
                Add(column.OriginalParameterName!, original);

            void Add(string name, object? value)
            {
                RelationalCommandBuilder.AddParameter(new QueryParameter(name,
                    Dependencies.SqlGenerationHelper.GenerateParameterName(name),
                    column.TypeMapping!, column.IsNullable, false));
                ParameterValues.Add(name, value);
            }
        }

        private static bool SameColumns(IReadOnlyModificationCommand a, IReadOnlyModificationCommand b)
        {
            if (a.TableName != b.TableName || a.Schema != b.Schema ||
                a.ColumnModifications.Count != b.ColumnModifications.Count) return false;
            for (var i = 0; i < a.ColumnModifications.Count; i++)
            {
                var left = a.ColumnModifications[i];
                var right = b.ColumnModifications[i];
                if (left.ColumnName != right.ColumnName || left.IsRead != right.IsRead) return false;
            }
            return true;
        }

        private void FinishInsert()
        {
            if (_pending == null) return;
            if (ResultSetMappings[^1] == ResultSetMapping.LastInResultSet)
                ((WriteGenerator)UpdateSqlGenerator).AppendGeneratedColumns(SqlBuilder, _pending);
            SqlBuilder.AppendLine(";");
            _pending = null;
        }

        public override void Complete(bool moreBatchesExpected)
        {
            // Only our VALUES writer guarantees that EF's parameter list is in
            // placeholder order. Numeric binding avoids repeatedly sending names.
            var insert = _pending != null;
            FinishInsert();
            base.Complete(moreBatchesExpected);
            if (StoreCommand!.RelationalCommand is ZoneTreeCommand command)
            {
                command.IsWrite = true;
                command.Boundaries = _boundaries;
                command.BindByOrdinal = _statements == 1 && insert && _orderedParameters;
            }
        }

        // A native statement executes on the first step. EF skips that step
        // when there are no generated values or concurrency results to read.
        protected override void Consume(RelationalDataReader reader)
        {
            if (reader.DbDataReader is NativeReader native)
            {
                if (_statements > 1) native.NextResult();
                else if (ResultSetMappings[0] == ResultSetMapping.NoResults) native.Read();
            }
            base.Consume(reader);
        }

        protected override async Task ConsumeAsync(RelationalDataReader reader, CancellationToken cancellationToken = default)
        {
            if (reader.DbDataReader is NativeReader native)
            {
                if (_statements > 1) await native.NextResultAsync(cancellationToken).ConfigureAwait(false);
                else if (ResultSetMappings[0] == ResultSetMapping.NoResults)
                    await native.ReadAsync(cancellationToken).ConfigureAwait(false);
            }
            await base.ConsumeAsync(reader, cancellationToken).ConfigureAwait(false);
        }
    }
}
