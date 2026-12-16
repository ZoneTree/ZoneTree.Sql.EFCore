using System.Collections;
using Microsoft.EntityFrameworkCore.Query.Internal;

namespace ZoneTree.Sql.EFCore;

#pragma warning disable EF1001, EF9101
// Keep EF's command inspection, async enumeration and diagnostic fallback.
// Only a flat synchronous projection can omit the result coordinator.
internal static class NativeRange
{
    public static SingleQueryingEnumerable<T> Create<T>(RelationalQueryContext context, QueryPlan plan,
        Func<QueryContext, DbDataReader, ResultContext, SingleQueryResultCoordinator, T> shape,
        Type contextType, bool standAlone, bool detailedErrors, bool threadChecks)
        => new Rows<T>(context, plan, shape, contextType, standAlone, detailedErrors, threadChecks);

    private sealed class Rows<T> : SingleQueryingEnumerable<T>
    {
        private readonly RelationalQueryContext _context;
        private readonly QueryPlan _plan;
        private readonly Func<QueryContext, DbDataReader, ResultContext, SingleQueryResultCoordinator, T> _shape;
        private readonly bool _threadChecks;

        public Rows(RelationalQueryContext context, QueryPlan plan,
            Func<QueryContext, DbDataReader, ResultContext, SingleQueryResultCoordinator, T> shape,
            Type contextType, bool standAlone, bool detailedErrors, bool threadChecks)
            : base(context, plan.Resolve, null, shape, contextType, standAlone, detailedErrors, threadChecks)
        {
            _context = context;
            _plan = plan;
            _shape = shape;
            _threadChecks = threadChecks;
        }

        public override IEnumerator<T> GetEnumerator()
            => _plan.GetNativeCommand(_context) is { } command
                ? new Cursor<T>(_context, command, _shape, _threadChecks)
                : base.GetEnumerator();
    }

    private sealed class Cursor<T>(RelationalQueryContext context, ZoneTreeCommand command,
        Func<QueryContext, DbDataReader, ResultContext, SingleQueryResultCoordinator, T> shape,
        bool threadChecks) : IEnumerator<T>
    {
        private NativeReader? _reader;
        private bool _disposed;
        public T Current { get; private set; } = default!;
        object IEnumerator.Current => Current!;
        public void Reset() => throw new NotSupportedException();

        public bool MoveNext()
        {
            if (_disposed) return false;
            using var guard = threadChecks ? ZoneTreeConcurrencyDetector.EnterSync(context.ConcurrencyDetector)
                : (ConcurrencyDetectorCriticalSectionDisposer?)null;
            try
            {
                if (_reader == null)
                {
                    EntityFrameworkMetricsData.ReportQueryExecuting();
                    var connection = (ZoneTreeConnection)context.Connection;
                    connection.Open();
                    try { _reader = connection.LeaseReader(command.CommandText); }
                    catch
                    {
                        connection.Close();
                        throw;
                    }
                    command.Bind(_reader, context.Parameters);
                }
                if (_reader.Read())
                {
                    Current = shape(context, _reader, null!, null!);
                    return true;
                }
                Current = default!;
                Dispose();
                return false;
            }
            catch (Exception ex)
            {
                Dispose();
                NativeTerminal.LogFailure(context, ex);
                throw;
            }
        }

        public void Dispose()
        {
            _disposed = true;
            if (_reader is not { } reader) return;
            _reader = null;
            try { reader.Dispose(); }
            finally { context.Connection.Close(); }
        }
    }
}
#pragma warning restore EF1001, EF9101
