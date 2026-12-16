using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

namespace ZoneTree.Sql.EFCore;

// Retain two immutable SQL templates so alternating null/non-null values
// don't regenerate SQL. No context, connection, reader or values are cached.
internal sealed class QueryPlan(SelectExpression select, RelationalParameterBasedSqlProcessor processor,
    IQuerySqlGeneratorFactory generator)
{
    private volatile Entry? _last;
    private volatile Entry? _previous;

    internal IRelationalCommandTemplate Resolve(Dictionary<string, object?> parameters)
    {
        var entry = _last;
        if (entry != null && entry.Matches(parameters)) return entry.Command;
        var previous = _previous;
        if (previous != null && previous.Matches(parameters)) return previous.Command;

        // EF may expand lists, substitute constants, or otherwise specialize the
        // SQL for a particular value. Always respect its cacheability decision.
#pragma warning disable EF1001
        var processed = processor.Process(select, parameters, out var canCache);
#pragma warning restore EF1001
        var command = generator.Create().GetCommand(processed);
        if (canCache)
        {
            _previous = entry;
            _last = new Entry(command, parameters);
        }
        return command;
    }

    public ZoneTreeCommand? GetNativeCommand(RelationalQueryContext context)
    {
        if (context.Connection is not ZoneTreeConnection { Options.NativeQueries: true }
            || context.ExecutionStrategy is not NonRetryingExecutionStrategy
            || ZoneTreeCommand.NeedsDiagnostics(context.CommandLogger)) return null;

        return Resolve(context.Parameters) is ZoneTreeCommand { CanBind: true } command ? command : null;
    }

    private sealed class Entry(IRelationalCommandTemplate command, Dictionary<string, object?> parameters)
    {
        public IRelationalCommandTemplate Command { get; } = command;
        private readonly (string Name, bool Null, int? Length)[] _shape = parameters
            .Select(p => (p.Key, p.Value == null, (p.Value as object[])?.Length)).ToArray();

        public bool Matches(Dictionary<string, object?> parameters)
        {
            if (parameters.Count != _shape.Length) return false;
            foreach (var (name, isNull, length) in _shape)
                if (!parameters.TryGetValue(name, out var value) || isNull != (value == null)
                    || length != (value as object[])?.Length)
                    return false;
            return true;
        }
    }
}
