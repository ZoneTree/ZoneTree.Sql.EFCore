using System.Text;

namespace ZoneTree.Sql.EFCore;

internal sealed class WriteGenerator(UpdateSqlGeneratorDependencies dependencies) : UpdateSqlGenerator(dependencies)
{
    internal void AppendInsertRow(StringBuilder sql, IReadOnlyModificationCommand command, bool first)
    {
        if (first)
        {
            AppendInsertCommandHeader(sql, command.TableName, command.Schema, command.ColumnModifications);
            AppendValuesHeader(sql, command.ColumnModifications);
        }
        else sql.Append(", ");
        AppendValues(sql, command.TableName, command.Schema, command.ColumnModifications);
    }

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
    // One parameterized script per batch. RETURNING produces one result set per
    // generated key or concurrency check. EF owns the transaction across batches.
    private readonly int _size = RelationalOptionsExtension.Extract(options).MaxBatchSize ?? 64;

    public ModificationCommandBatch Create() => new Batch(dependencies, _size);

    private sealed class Batch(ModificationCommandBatchFactoryDependencies dependencies, int size)
        : AffectedCountModificationCommandBatch(dependencies, size)
    {
        private IReadOnlyModificationCommand? _pending;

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
            // Coalesce only inserts with no values to propagate. Generated keys
            // keep their own RETURNING result even if the table shapes match.
            if (UpdateSqlGenerator is WriteGenerator generator &&
                command is { EntityState: EntityState.Added, StoreStoredProcedure: null, ColumnModifications.Count: > 0 }
                && command.ColumnModifications.All(c => c.IsWrite && !c.IsRead))
            {
                if (_pending != null && !SameColumns(_pending, command)) FinishInsert();
                generator.AppendInsertRow(SqlBuilder, command, _pending == null);
                _pending = command;
                SetRequiresTransaction(ResultSetMappings.Count > 0);
                ResultSetMappings.Add(ResultSetMapping.NoResults);
                AddParameters(command);
                return;
            }
            FinishInsert();
            base.AddCommand(command);
        }

        private static bool SameColumns(IReadOnlyModificationCommand a, IReadOnlyModificationCommand b)
        {
            if (a.TableName != b.TableName || a.Schema != b.Schema ||
                a.ColumnModifications.Count != b.ColumnModifications.Count) return false;
            for (var i = 0; i < a.ColumnModifications.Count; i++)
                if (a.ColumnModifications[i].ColumnName != b.ColumnModifications[i].ColumnName) return false;
            return true;
        }

        private void FinishInsert()
        {
            if (_pending == null) return;
            SqlBuilder.AppendLine(";");
            _pending = null;
        }

        public override void Complete(bool moreBatchesExpected)
        {
            FinishInsert();
            base.Complete(moreBatchesExpected);
        }
    }
}
