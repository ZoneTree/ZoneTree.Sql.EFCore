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
    private int _syncThread;

    // Flat synchronous queries never suspend inside MoveNext. Use the thread
    // as owner only until that call returns. Respect an existing async owner
    // and share the same lock with every other operation on the context.
    internal static ConcurrencyDetectorCriticalSectionDisposer EnterSync(IConcurrencyDetector detector)
        => detector is ZoneTreeConcurrencyDetector local ? local.Enter(true) : detector.EnterCriticalSection();

    public ConcurrencyDetectorCriticalSectionDisposer EnterCriticalSection() => Enter(false);

    private ConcurrencyDetectorCriticalSectionDisposer Enter(bool synchronous)
    {
        lock (_gate)
        {
            if (_depth == 0)
            {
                if (synchronous) _syncThread = Environment.CurrentManagedThreadId;
                else _flow.Value = _owner = new object();
            }
            else if (_syncThread != 0 ? _syncThread != Environment.CurrentManagedThreadId : !ReferenceEquals(_owner, _flow.Value))
                throw new InvalidOperationException(CoreStrings.ConcurrentMethodInvocation);
            ++_depth;
        }
        return new(this);
    }

    public void ExitCriticalSection()
    {
        lock (_gate)
        {
            if (--_depth != 0) return;
            if (_syncThread != 0) _syncThread = 0;
            else _flow.Value = _owner = null;
        }
    }
}
