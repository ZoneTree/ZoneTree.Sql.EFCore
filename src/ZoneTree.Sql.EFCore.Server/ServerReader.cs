using System.Data.Common;
using ZoneTree.Sql.Client;
using ZoneTree.Sql.Types;

namespace ZoneTree.Sql.EFCore;

internal sealed class ServerReader : NativeReader
{
    private ZoneTreeSqlClientSession.StatementLease _lease;
    private ZoneTreeSqlClientStatement _statement = null!;

    internal ServerReader(DbConnection connection, string sql, TimeSpan timeout)
        => Reopen(connection, sql, timeout);

    protected override void Acquire(DbConnection connection, string sql, TimeSpan timeout)
    {
        _lease = ((ZoneTreeSqlClientConnection)connection).NativeSession.LeaseStatement(sql);
        _statement = _lease.Statement;
        _statement.Timeout = timeout;
    }

    internal override void Bind(string name, object? value) => _statement.Bind(name, value);
    internal override void Bind(int ordinal, object? value) => _statement.Bind(ordinal, value);
    internal override void BindInteger(int ordinal, long value) => _statement.Bind(ordinal, value);
    private bool _batch;

    internal override void EnableBatch() => _batch = true;

    protected override bool Step() => _batch
        ? _statement.ReadResultAsync().AsTask().GetAwaiter().GetResult() : _statement.Step();

    protected override ValueTask<bool> StepAsync(CancellationToken token)
        => _batch ? _statement.ReadResultAsync(token) : _statement.StepAsync(token);

    public override bool NextResult() => _batch && NextResultAsync(default).GetAwaiter().GetResult();

    public override async Task<bool> NextResultAsync(CancellationToken cancellationToken)
    {
        if (!_batch || IsClosed) return false;
        ResetResult();
        while (await _statement.NextResultAsync(cancellationToken).ConfigureAwait(false))
            if (_statement.ColumnCount != 0) return true;
        return false;
    }

    protected override ValueTask ReleaseAsync()
    {
        var lease = _lease;
        _lease = default;
        _statement = null!;
        return lease.DisposeAsync();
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
