using Microsoft.EntityFrameworkCore.Query.Internal;

namespace ZoneTree.Sql.EFCore;

// A single execution with no escaping enumerator needs just one critical
// section. EF still supplies the projection, conversions and LIMIT 1/2.
#pragma warning disable EF1001, EF9101
internal static class NativeTerminal
{
    public static T Read<T>(RelationalQueryContext context, ZoneTreeCommand command,
        Func<QueryContext, DbDataReader, ResultContext, SingleQueryResultCoordinator, T> shape,
        bool orDefault, bool threadChecks)
        => Execute(context, command, shape, orDefault, threadChecks, new Parameters(command));

    internal interface IBindings
    {
        void Bind(NativeReader reader, RelationalQueryContext context);
    }

    private readonly struct Parameters(ZoneTreeCommand command) : IBindings
    {
        public void Bind(NativeReader reader, RelationalQueryContext context) => command.Bind(reader, context.Parameters);
    }

    internal static T Execute<T, TBindings>(RelationalQueryContext context, ZoneTreeCommand command,
        Func<QueryContext, DbDataReader, ResultContext, SingleQueryResultCoordinator, T> shape,
        bool orDefault, bool threadChecks, TBindings bindings) where TBindings : struct, IBindings
    {
        using var guard = threadChecks ? ZoneTreeConcurrencyDetector.EnterSync(context.ConcurrencyDetector) : (ConcurrencyDetectorCriticalSectionDisposer?)null;
        var connection = (ZoneTreeConnection)context.Connection;
        EntityFrameworkMetricsData.ReportQueryExecuting();
        T value = default!;
        bool found, extra;
        try
        {
            connection.Open();
            try
            {
                using var reader = connection.LeaseReader(command.CommandText);
                bindings.Bind(reader, context);
                found = reader.Read();
                if (found) value = shape(context, reader, null!, null!);
                extra = found && reader.Read();
            }
            finally { connection.Close(); }
        }
        catch (Exception ex)
        {
            LogFailure(context, ex);
            throw;
        }
        return Result(value, found, extra, orDefault);
    }

    public static async Task<T> ReadAsync<T>(RelationalQueryContext context, ZoneTreeCommand command,
        Func<QueryContext, DbDataReader, ResultContext, SingleQueryResultCoordinator, T> shape,
        bool orDefault, bool threadChecks)
    {
        var token = context.CancellationToken;
        token.ThrowIfCancellationRequested();
        using var guard = threadChecks ? context.ConcurrencyDetector.EnterCriticalSection() : (ConcurrencyDetectorCriticalSectionDisposer?)null;
        var connection = (ZoneTreeConnection)context.Connection;
        EntityFrameworkMetricsData.ReportQueryExecuting();
        T value = default!;
        bool found, extra;
        try
        {
            await connection.OpenAsync(token).ConfigureAwait(false);
            try
            {
                var reader = connection.LeaseReader(command.CommandText);
                await using (reader.ConfigureAwait(false))
                {
                    command.Bind(reader, context.Parameters);
                    found = await reader.ReadAsync(token).ConfigureAwait(false);
                    if (found) value = shape(context, reader, null!, null!);
                    extra = found && await reader.ReadAsync(token).ConfigureAwait(false);
                }
            }
            finally { await connection.CloseAsync().ConfigureAwait(false); }
        }
        catch (Exception ex)
        {
            LogFailure(context, ex);
            throw;
        }
        return Result(value, found, extra, orDefault);
    }

    private static T Result<T>(T value, bool found, bool extra, bool orDefault)
    {
        if (extra) throw new InvalidOperationException(CoreStrings.SequenceContainsMoreThanOneElement);
        if (!found && !orDefault) throw new InvalidOperationException(CoreStrings.SequenceContainsNoElements);
        return value;
    }

    internal static void LogFailure(RelationalQueryContext context, Exception ex)
    {
        if (context.ExceptionDetector.IsCancellation(ex, context.CancellationToken))
            context.QueryLogger.QueryCanceled(context.Context.GetType());
        else
            context.QueryLogger.QueryIterationFailed(context.Context.GetType(), ex);
    }
}
#pragma warning restore EF1001, EF9101
