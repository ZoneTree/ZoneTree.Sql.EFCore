using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

namespace ZoneTree.Sql.EFCore;

internal sealed partial class Translator
{
    // EF renders temporal constants as quoted text. CAST('1900-...' AS INTEGER)
    // reads only the numeric prefix, whereas typed columns and parameters
    // cast to their complete tick count.
    internal static SqlExpression TemporalTicks(ISqlExpressionFactory factory, SqlExpression expression)
        => expression switch
        {
            SqlConstantExpression { Value: DateTime date } => factory.Constant(date.Ticks),
            SqlConstantExpression { Value: TimeOnly time } => factory.Constant(time.Ticks),
            SqlConstantExpression { Value: TimeSpan span } => factory.Constant(span.Ticks),
            _ => factory.Convert(expression, typeof(long))
        };

    internal static SqlExpression? AtOffset(ISqlExpressionFactory factory, SqlExpression value, TimeSpan offset)
    {
        if (offset.Ticks % TimeSpan.TicksPerMinute != 0 || Math.Abs(offset.TotalHours) > 14) return null;
        // A constructor supplies a wall clock and ToOffset supplies UTC. Check
        // the other clock before formatting, since a vectorized predicate can
        // evaluate the timestamp cast even for rows excluded by another filter.
        var fromUtc = value.Type == typeof(DateTimeOffset);
        var source = TemporalTicks(factory, fromUtc ? factory.Convert(value, typeof(DateTime)) : value);
        var shift = fromUtc ? offset.Ticks : -offset.Ticks;
        var valid = shift switch
        {
            > 0 => factory.LessThanOrEqual(source, factory.Constant(DateTime.MaxValue.Ticks - shift)),
            < 0 => factory.GreaterThanOrEqual(source, factory.Constant(-shift)),
            _ => factory.IsNotNull(source)
        };
        var ticks = fromUtc ? factory.Add(source, factory.Constant(offset.Ticks)) : source;
        var seconds = factory.Divide(ticks, factory.Constant(TimeSpan.TicksPerSecond));
        var unix = factory.Subtract(seconds, factory.Constant(DateTime.UnixEpoch.Ticks / TimeSpan.TicksPerSecond));
        var whole = factory.Function("datetime", [unix, factory.Constant("unixepoch")], true, [true, false], typeof(string));
        var fraction = factory.Modulo(ticks, factory.Constant(TimeSpan.TicksPerSecond));
        var suffix = (offset < TimeSpan.Zero ? "-" : "+") + offset.Duration().ToString(@"hh\:mm");
        var stamp = factory.Function("printf", [factory.Constant("%s.%07d" + suffix), whole, fraction],
            true, [false, false, false], typeof(DateTimeOffset));
        return factory.Case([new CaseWhenClause(valid, stamp)], null);
    }

    private SqlExpression? DurationMember(SqlExpression value, string name)
    {
        var ticks = TemporalTicks(sql, value);
        if (name == nameof(TimeSpan.Ticks)) return ticks;
        if (name == nameof(TimeSpan.TotalNanoseconds))
            return sql.Multiply(sql.Convert(ticks, typeof(double)), sql.Constant(100d));
        if (name == nameof(TimeSpan.Nanoseconds))
            return sql.Convert(sql.Multiply(sql.Modulo(ticks, sql.Constant(10L)), sql.Constant(100L)), typeof(int));
        var (unit, modulus) = name switch
        {
            "Days" or "TotalDays" => (TimeSpan.TicksPerDay, 0L),
            "Hours" or "TotalHours" => (TimeSpan.TicksPerHour, 24L),
            "Minutes" or "TotalMinutes" => (TimeSpan.TicksPerMinute, 60L),
            "Seconds" or "TotalSeconds" => (TimeSpan.TicksPerSecond, 60L),
            "Milliseconds" or "TotalMilliseconds" => (TimeSpan.TicksPerMillisecond, 1000L),
            "Microseconds" or "TotalMicroseconds" => (TimeSpan.TicksPerMicrosecond, 1000L),
            _ => (0L, 0L)
        };
        if (unit == 0) return null;
        if (name.StartsWith("Total", StringComparison.Ordinal))
            return sql.Divide(sql.Convert(ticks, typeof(double)), sql.Constant((double)unit));
        var part = sql.Divide(ticks, sql.Constant(unit));
        return sql.Convert(modulus == 0 ? part : sql.Modulo(part, sql.Constant(modulus)), typeof(int));
    }

    private SqlExpression WithFraction(SqlExpression whole, SqlExpression ticks, Type type)
    {
        var fraction = sql.Modulo(ticks, sql.Constant(TimeSpan.TicksPerSecond));
        var suffix = Call("printf", typeof(string), sql.Constant(".%07d"), fraction);
        // EF compensates string concatenation with empty strings. When an
        // optional join has no row, that would cast a bare fraction to a date.
        var value = sql.Case([new CaseWhenClause(sql.IsNotNull(whole), sql.Add(whole, suffix))], null);
        return sql.Convert(value, type);
    }

    private SqlExpression? TranslateAddition(SqlExpression instance, SqlExpression amount, Type type, string method)
    {
        if (type != typeof(DateOnly) && method is not ("AddYears" or "AddMonths"))
        {
            var scale = method switch
            {
                "AddDays" => TimeSpan.TicksPerDay, "AddHours" => TimeSpan.TicksPerHour,
                "AddMinutes" => TimeSpan.TicksPerMinute, "AddSeconds" => TimeSpan.TicksPerSecond,
                "AddMilliseconds" => TimeSpan.TicksPerMillisecond, "AddMicroseconds" => TimeSpan.TicksPerMicrosecond,
                "AddTicks" or "Add" when amount.Type == typeof(long) || amount.Type == typeof(TimeSpan) => 1L,
                _ => 0L
            };
            if (scale == 0) return null;
            var delta = scale == 1 ? sql.Convert(amount, typeof(long))
                : sql.Convert(sql.Multiply(amount, sql.Constant((double)scale)), typeof(long));
            SqlExpression ticks = sql.Add(TemporalTicks(sql, instance), delta);
            if (type == typeof(TimeOnly))
            {
                var day = sql.Constant(TimeSpan.TicksPerDay);
                ticks = sql.Modulo(sql.Add(sql.Modulo(ticks, day), day), day);
            }
            var seconds = sql.Divide(ticks, sql.Constant(TimeSpan.TicksPerSecond));
            var unix = type == typeof(TimeOnly) ? seconds :
                sql.Subtract(seconds, sql.Constant(DateTime.UnixEpoch.Ticks / TimeSpan.TicksPerSecond));
            var clock = Call(type == typeof(TimeOnly) ? "time" : "datetime", typeof(string), unix, sql.Constant("unixepoch"));
            return WithFraction(clock, ticks, type);
        }

        var unit = method switch { "AddYears" => " years", "AddMonths" => " months", "AddDays" => " days", _ => null };
        if (unit == null) return null;
        var modifier = sql.Add(sql.Convert(amount, typeof(string)), sql.Constant(unit));
        var function = type == typeof(DateOnly) ? "date" : "datetime";
        SqlExpression value = Call(function, typeof(string), instance, modifier);
        if (method is "AddMonths" or "AddYears")
        {
            // Earlier drivers clamp by default and return NULL for the floor modifier.
            var clamped = sql.Function(function, [instance, modifier, sql.Constant("floor")],
                nullable: true, [false, false, false], typeof(string));
            value = sql.Coalesce(clamped, value);
        }
        return type == typeof(DateOnly) ? sql.Convert(value, type)
            : WithFraction(value, TemporalTicks(sql, instance), type);
    }
}
