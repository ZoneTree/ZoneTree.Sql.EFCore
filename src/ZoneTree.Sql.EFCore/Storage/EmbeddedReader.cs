using ZoneTree.Sql.Types;

namespace ZoneTree.Sql.EFCore;

internal class EmbeddedReader : NativeReader
{
    private ZoneTreeSqlSession.StatementLease _lease;
    private ZoneTreeSqlStatement _statement = null!;

    protected EmbeddedReader() { }

    internal EmbeddedReader(DbConnection connection, string sql, TimeSpan timeout)
        => Reopen(connection, sql, timeout);

    protected override void Acquire(DbConnection connection, string sql, TimeSpan timeout)
    {
        _lease = ((ZoneTreeSqlConnection)connection).NativeSession.LeaseStatement(sql);
        _statement = _lease.Statement;
        _statement.Timeout = timeout;
    }

    internal override void Bind(string name, object? value) => _statement.Bind(name, value);
    internal override void Bind(int ordinal, object? value) => _statement.Bind(ordinal, value);
    internal override void BindInteger(int ordinal, long value) => _statement.Bind(ordinal, value);
    protected override bool Step() => _statement.Step();
    protected override ValueTask<bool> StepAsync(CancellationToken token) => _statement.StepAsync(token);
    protected override ValueTask ReleaseAsync()
    {
        var lease = _lease;
        _lease = default;
        _statement = null!;
        lease.Dispose();
        return default;
    }

    public override int FieldCount
    {
        get { EnsureMetadata(); return _statement.ColumnCount; }
    }
    protected override SqlType ColumnType(int ordinal)
    {
        EnsureMetadata();
        return _statement.GetColumnType(ordinal);
    }
    public override string GetName(int ordinal)
    {
        EnsureMetadata();
        return _statement.GetName(ordinal);
    }
    public override string GetDataTypeName(int ordinal)
    {
        EnsureMetadata();
        return _statement.GetDeclaredType(ordinal);
    }
    public override bool IsDBNull(int ordinal) => _statement.IsNull(ordinal);
    public override long GetInt64(int ordinal) => _statement.GetInt64(ordinal);
    public override int GetInt32(int ordinal) => _statement.GetInt32(ordinal);
    public override decimal GetDecimal(int ordinal) => _statement.GetDecimal(ordinal);
    public override double GetDouble(int ordinal) => _statement.GetDouble(ordinal);
    public override string GetString(int ordinal) => _statement.GetString(ordinal);
    protected override byte[] Blob(int ordinal) => _statement.GetBlob(ordinal);
    protected override SqlValue Value(int ordinal) => _statement.GetValue(ordinal);
}

// Embedded sessions lease one prepared statement at a time. EF advances
// after each RETURNING result and expects intervening writes to run too.
internal sealed class EmbeddedBatch(DbConnection connection, ZoneTreeCommand command,
    IReadOnlyDictionary<string, object?> values, TimeSpan timeout) : EmbeddedReader
{
    private int _index;
    private WriteBoundary _start;
    private bool _leased;

    public override bool NextResult() => Advance(default, async: false).GetAwaiter().GetResult();

    public override Task<bool> NextResultAsync(CancellationToken cancellationToken)
        => Advance(cancellationToken, async: true).AsTask();

    private async ValueTask<bool> Advance(CancellationToken token, bool async)
    {
        if (IsClosed) return false;
        var boundaries = command.Boundaries!;
        while (_index <= boundaries.Count)
        {
            token.ThrowIfCancellationRequested();
            if (_leased) Close();
            var end = _index < boundaries.Count ? boundaries[_index]
                : new WriteBoundary(command.CommandText.Length, command.Parameters.Count);
            Reopen(connection, command.CommandText[_start.Text..end.Text], timeout);
            _leased = true;
            for (int i = _start.Parameter; i < end.Parameter; ++i)
                ((QueryParameter)command.Parameters[i]).Bind(this, values, 0);
            _start = end;
            ++_index;
            if (FieldCount != 0) return true;
            if (async) await ReadAsync(token).ConfigureAwait(false);
            else Read();
        }
        return false;
    }
}
