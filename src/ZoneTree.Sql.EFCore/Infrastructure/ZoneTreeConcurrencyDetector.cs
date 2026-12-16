namespace ZoneTree.Sql.EFCore;

// EF enters this guard for every MoveNext. Keep the recursion count in the
// scoped service and flow only an ownership token. Clearing the last value
// lets the runtime return to its empty ExecutionContext without boxing a zero.
internal sealed class ZoneTreeConcurrencyDetector : IConcurrencyDetector
{
    private readonly AsyncLocal<object?> _flow = new();
    private readonly Lock _gate = new();
    private object? _owner;
    private int _depth;

    public ConcurrencyDetectorCriticalSectionDisposer EnterCriticalSection()
    {
        lock (_gate)
        {
            if (_owner == null)
                _flow.Value = _owner = new object();
            else if (!ReferenceEquals(_owner, _flow.Value))
                throw new InvalidOperationException(CoreStrings.ConcurrentMethodInvocation);
            ++_depth;
        }
        return new(this);
    }

    public void ExitCriticalSection()
    {
        lock (_gate)
        {
            if (--_depth == 0)
                _flow.Value = _owner = null;
        }
    }
}
