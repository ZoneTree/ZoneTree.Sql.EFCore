namespace ZoneTree.Sql.EFCore;

internal sealed class ZoneTreeExceptionDetector : IExceptionDetector
{
    // Driver reads interrupted in flight surface the engine error code.
    // Timeouts and explicit command interrupts can use the same code.
    public bool IsCancellation(Exception exception, CancellationToken cancellationToken = default)
        => exception is OperationCanceledException || cancellationToken.IsCancellationRequested
            && exception is ZoneTreeSqlException { Code: ZoneTreeSqlErrorCode.Interrupt };
}
