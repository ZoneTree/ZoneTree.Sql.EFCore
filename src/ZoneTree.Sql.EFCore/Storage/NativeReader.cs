using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using ZoneTree.Sql.Types;

namespace ZoneTree.Sql.EFCore;

// EF's compiled shaper consumes a DbDataReader. This adapter owns one leased
// statement at a time for a generated LINQ query or write batch.
internal abstract class NativeReader : DbDataReader
{
    private bool _closed;
    private bool _hasRows;
    private bool _finished;
    private bool _pending;

    // Reuse is limited to provider-owned readers that never escape as DbDataReader.
    internal void Reopen(DbConnection connection, string sql, TimeSpan timeout)
    {
        Acquire(connection, sql, timeout);
        _closed = _pending = _finished = _hasRows = false;
    }

    protected abstract void Acquire(DbConnection connection, string sql, TimeSpan timeout);
    internal abstract void Bind(string name, object? value);
    internal abstract void Bind(int ordinal, object? value);
    internal abstract void BindInteger(int ordinal, long value);
    protected abstract bool Step();
    protected abstract ValueTask<bool> StepAsync(CancellationToken token);
    protected abstract ValueTask ReleaseAsync();
    protected abstract SqlType ColumnType(int ordinal);
    protected abstract SqlValue Value(int ordinal);
    protected abstract byte[] Blob(int ordinal);

    public sealed override bool IsClosed => _closed;
    // A remote statement receives its metadata with the first step. A caller
    // inspecting metadata before Read must not lose that first row.
    protected void EnsureMetadata()
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (!_hasRows && !_finished) _pending = Moved(Step());
    }

    public sealed override bool HasRows
    {
        get { EnsureMetadata(); return _hasRows; }
    }
    public sealed override int RecordsAffected => -1;
    public sealed override int Depth => 0;
    internal virtual void EnableBatch() => throw new NotSupportedException();

    protected void ResetResult() => _pending = _finished = _hasRows = false;
    public override bool NextResult() => false;

    private bool Moved(bool result)
    {
        _hasRows |= result;
        _finished = !result;
        return result;
    }

    public sealed override bool Read()
    {
        if (!_pending) return !_closed && !_finished && Moved(Step());
        _pending = false;
        return true;
    }

    public sealed override async Task<bool> ReadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_pending) return Read();
        try
        {
            return !_closed && !_finished && Moved(await StepAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (ZoneTreeSqlException e) when (e.Code == ZoneTreeSqlErrorCode.Interrupt && cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException("Query cancelled.", e, cancellationToken);
        }
    }

    public sealed override ValueTask DisposeAsync()
    {
        if (_closed) return default;
        _closed = true;
        return ReleaseAsync();
    }

    public sealed override Task CloseAsync() => DisposeAsync().AsTask();
    public sealed override void Close() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    public sealed override object this[int ordinal] => GetValue(ordinal);
    public sealed override object this[string name] => GetValue(GetOrdinal(name));
    public sealed override object GetValue(int ordinal) => Value(ordinal).ToObject() ?? DBNull.Value;
    public sealed override int GetValues(object[] values)
    {
        int count = Math.Min(values.Length, FieldCount);
        for (int i = 0; i < count; ++i) values[i] = GetValue(i);
        return count;
    }

    public sealed override int GetOrdinal(string name)
    {
        for (int i = 0; i < FieldCount; ++i)
            if (string.Equals(name, GetName(i), StringComparison.OrdinalIgnoreCase)) return i;
        throw new IndexOutOfRangeException(name);
    }

    [return: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicProperties)]
    public sealed override Type GetFieldType(int ordinal) => ColumnType(ordinal) switch
    {
        SqlType.Integer => typeof(long), SqlType.Real => typeof(double), SqlType.Text => typeof(string),
        SqlType.Blob => typeof(byte[]), SqlType.Boolean => typeof(bool), SqlType.Decimal => typeof(decimal),
        SqlType.Date => typeof(DateOnly), SqlType.Time => typeof(TimeOnly), SqlType.Timestamp => typeof(DateTime),
        SqlType.Uuid => typeof(Guid), _ => typeof(object)
    };
    public sealed override IEnumerator GetEnumerator() => new DbEnumerator(this, false);
    public sealed override short GetInt16(int ordinal) => checked((short)GetInt64(ordinal));
    public sealed override byte GetByte(int ordinal) => checked((byte)GetInt64(ordinal));
    public sealed override bool GetBoolean(int ordinal) => GetInt64(ordinal) != 0;
    public sealed override float GetFloat(int ordinal) => (float)GetDouble(ordinal);
    public sealed override char GetChar(int ordinal) => GetString(ordinal).FirstOrDefault();

    public sealed override Guid GetGuid(int ordinal)
    {
        var v = Value(ordinal);
        return v.Type switch
        {
            SqlType.Uuid => v.Guid,
            SqlType.Blob => new Guid(v.Span),
            _ => Guid.Parse(GetString(ordinal))
        };
    }

    public sealed override DateTime GetDateTime(int ordinal)
    {
        var v = Value(ordinal);
        return v.Type switch
        {
            SqlType.Timestamp => v.TimestampValue,
            SqlType.Date => v.DateValue.ToDateTime(TimeOnly.MinValue),
            SqlType.Integer => DateTimeOffset.FromUnixTimeSeconds(v.ToInt64()).UtcDateTime,
            _ => DateTime.Parse(GetString(ordinal), CultureInfo.InvariantCulture)
        };
    }

    public sealed override T GetFieldValue<T>(int ordinal)
    {
        if (typeof(T) == typeof(byte[])) return (T)(object)Blob(ordinal);
        var v = Value(ordinal);
        if (typeof(T) == typeof(DateOnly))
            return (T)(object)(v.Type == SqlType.Date ? v.DateValue : DateOnly.FromDateTime(GetDateTime(ordinal)));
        if (typeof(T) == typeof(TimeOnly))
            return (T)(object)(v.Type == SqlType.Time ? v.TimeValue : TimeOnly.Parse(GetString(ordinal), CultureInfo.InvariantCulture));
        var value = v.ToObject();
        return value is T typed ? typed : (T)Convert.ChangeType(value, typeof(T), CultureInfo.InvariantCulture);
    }

    public sealed override long GetBytes(int ordinal, long offset, byte[]? buffer, int start, int count)
        => Copy<byte>(Blob(ordinal), offset, buffer, start, count);

    public sealed override long GetChars(int ordinal, long offset, char[]? buffer, int start, int count)
        => Copy<char>(GetString(ordinal), offset, buffer, start, count);

    private static long Copy<T>(ReadOnlySpan<T> source, long offset, T[]? buffer, int start, int count)
    {
        if (buffer == null) return source.Length;
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        if (offset >= source.Length) return 0;
        var length = Math.Min(count, source.Length - (int)offset);
        source.Slice((int)offset, length).CopyTo(buffer.AsSpan(start, length));
        return length;
    }
}
