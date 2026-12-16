using System.Reflection;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

namespace ZoneTree.Sql.EFCore;

internal sealed class Methods : RelationalMethodCallTranslatorProvider
{
    public Methods(RelationalMethodCallTranslatorProviderDependencies dependencies) : base(dependencies)
        => AddTranslators([new Translator(dependencies.SqlExpressionFactory)]);
}

internal sealed class Members : RelationalMemberTranslatorProvider
{
    public Members(RelationalMemberTranslatorProviderDependencies dependencies) : base(dependencies)
        => AddTranslators([new Translator(dependencies.SqlExpressionFactory)]);
}

internal sealed class Translator(ISqlExpressionFactory sql) : IMethodCallTranslator, IMemberTranslator
{
    private SqlExpression Call(string function, Type type, params SqlExpression[] args)
        => sql.Function(function, args, nullable: true, argumentsPropagateNullability: args.Select(_ => true), type);

    public SqlExpression? Translate(SqlExpression? instance, MemberInfo member, Type returnType,
        IDiagnosticsLogger<DbLoggerCategory.Query> logger)
    {
        if (member.DeclaringType == typeof(string) && member.Name == nameof(string.Length))
            return Call("length", typeof(int), instance!);

        if (member.DeclaringType == typeof(DateTimeOffset) && instance != null)
        {
            if (member.Name is "UtcDateTime" or "UtcTicks")
            {
                var utc = sql.Convert(instance, typeof(DateTime));
                return member.Name == "UtcTicks" ? sql.Convert(utc, typeof(long)) : utc;
            }
            var text = sql.Convert(instance, typeof(string));
            var clock = Call("substr", typeof(string), text, sql.Constant(1),
                sql.Subtract(Call("length", typeof(int), text), sql.Constant(6)));
            instance = sql.Convert(clock, typeof(DateTime));
            if (member.Name == nameof(DateTimeOffset.DateTime)) return instance;
        }
        else if (member.DeclaringType == typeof(TimeSpan) && member.Name == nameof(TimeSpan.Ticks))
            return sql.Convert(instance!, typeof(long));
        else if (member.DeclaringType != typeof(DateOnly) && member.DeclaringType != typeof(TimeOnly) &&
            member.DeclaringType != typeof(DateTime)) return null;

        if (instance == null)
            return member.Name switch
            {
                nameof(DateTime.UtcNow) => sql.Convert(Call("datetime", typeof(string), sql.Constant("now"), sql.Constant("subsec")), returnType),
                nameof(DateTime.Now) => sql.Convert(Call("datetime", typeof(string), sql.Constant("now"), sql.Constant("localtime"), sql.Constant("subsec")), returnType),
                nameof(DateTime.Today) => sql.Convert(Call("date", typeof(string), sql.Constant("now"), sql.Constant("localtime")), returnType),
                _ => null
            };

        // An explicit INTEGER cast returns the engine's exact day number
        // or 100 ns ticks. Text date functions only expose milliseconds.
        if (member.Name is "Ticks" or "DayNumber") return sql.Convert(instance, returnType);
        if (member.Name is "Millisecond" or "Microsecond" or "Nanosecond")
        {
            var ticks = sql.Convert(instance, typeof(long));
            var part = member.Name switch
            {
                "Millisecond" => sql.Divide(ticks, sql.Constant(TimeSpan.TicksPerMillisecond)),
                "Microsecond" => sql.Divide(ticks, sql.Constant(TimeSpan.TicksPerMicrosecond)),
                _ => sql.Multiply(sql.Modulo(ticks, sql.Constant(10L)), sql.Constant(100L))
            };
            return sql.Convert(sql.Modulo(part, sql.Constant(1000L)), typeof(int));
        }

        var format = member.Name switch
        {
            "Year" => "%Y", "Month" => "%m", "Day" => "%d", "Hour" => "%H",
            "Minute" => "%M", "Second" => "%S", "DayOfYear" => "%j", "DayOfWeek" => "%w",
            _ => null
        };
        if (format != null)
            return sql.Convert(Call("strftime", typeof(string), sql.Constant(format), instance), returnType);
        return member.Name == nameof(DateTime.Date)
            ? sql.Convert(Call("date", typeof(string), instance), returnType) : null;
    }

    public SqlExpression? Translate(SqlExpression? instance, MethodInfo method, IReadOnlyList<SqlExpression> args,
        IDiagnosticsLogger<DbLoggerCategory.Query> logger)
    {
        var type = method.ReturnType;
        if (method.DeclaringType == typeof(ZoneTreeDbFunctionsExtensions))
        {
            var function = method.Name switch
            {
                nameof(ZoneTreeDbFunctionsExtensions.JsonExtract) => "json_extract",
                nameof(ZoneTreeDbFunctionsExtensions.JsonType) => "json_type",
                nameof(ZoneTreeDbFunctionsExtensions.JsonArrayLength) => "json_array_length",
                nameof(ZoneTreeDbFunctionsExtensions.JsonValid) => "json_valid",
                nameof(ZoneTreeDbFunctionsExtensions.JsonPatch) => "json_patch",
                _ => null
            };
            return function == null ? null : sql.Function(function, args.Skip(1), true,
                args.Skip(1).Select(_ => false), Nullable.GetUnderlyingType(type) ?? type);
        }
        if (method.DeclaringType == typeof(Enumerable) && method.Name == nameof(Enumerable.SequenceEqual)
            && args.Count == 2 && args.All(a => a.Type == typeof(byte[]) && a.TypeMapping?.ElementTypeMapping == null))
            return sql.Equal(args[0], args[1]);
        if (instance != null && method.Name == nameof(object.ToString) && args.Count == 0 &&
            !instance.Type.IsEnum && instance.TypeMapping?.Converter == null && Type.GetTypeCode(instance.Type) is
                TypeCode.Byte or TypeCode.SByte or TypeCode.Int16 or TypeCode.UInt16 or
                TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.Char)
            return sql.Coalesce(sql.Convert(instance, typeof(string)), sql.Constant(""));
        if (method.DeclaringType == typeof(Math) || method.DeclaringType == typeof(MathF) ||
            method.DeclaringType == typeof(decimal))
        {
            if (method.Name == "Round") return Round(method, args);
            var name = method.Name switch
            {
                "Abs" => "abs", "Ceiling" => "ceil", "Floor" => "floor", "Truncate" => "trunc",
                "Sqrt" => "sqrt", "Pow" => "pow", "Exp" => "exp", "Sin" => "sin", "Cos" => "cos",
                "Tan" => "tan", "Log10" => "log10", "Log" when args.Count == 1 => "ln",
                "Acos" => "acos", "Asin" => "asin", "Atan" => "atan", "Atan2" => "atan2",
                "Cosh" => "cosh", "Sinh" => "sinh", "Tanh" => "tanh", "Log2" => "log2",
                "Min" => "min", "Max" => "max", "Sign" => "sign",
                _ => null
            };
            return name == null ? null : Call(name, type, [.. args]);
        }

        if (method.DeclaringType == typeof(Enumerable) && type == typeof(char) && args.Count == 1
            && args[0].Type == typeof(string)
            && method.Name is nameof(Enumerable.FirstOrDefault) or nameof(Enumerable.LastOrDefault))
        {
            // An empty string has no substring, but FirstOrDefault and
            // LastOrDefault both return the NUL character in that case.
            var index = method.Name == nameof(Enumerable.FirstOrDefault) ? 1 : -1;
            return sql.Case([new CaseWhenClause(sql.Equal(args[0], sql.Constant("")),
                Call("char", type, sql.Constant(0)))],
                Call("substr", type, args[0], sql.Constant(index), sql.Constant(1)));
        }

        if (method.DeclaringType == typeof(DateOnly) && method.Name == nameof(DateOnly.FromDateTime))
            return sql.Convert(Call("date", typeof(string), args[0]), type);
        if (method.DeclaringType == typeof(TimeOnly) && method.Name == nameof(TimeOnly.FromDateTime))
            return WithFraction(Call("time", typeof(string), args[0]), sql.Convert(args[0], typeof(long)), type);
        if (instance != null && method.DeclaringType == typeof(TimeOnly) && method.Name == nameof(TimeOnly.IsBetween))
        {
            var afterStart = sql.GreaterThanOrEqual(instance, args[0]);
            var beforeEnd = sql.LessThan(instance, args[1]);
            return sql.OrElse(sql.AndAlso(afterStart, beforeEnd),
                sql.AndAlso(sql.GreaterThan(args[0], args[1]), sql.OrElse(afterStart, beforeEnd)));
        }
        if (instance != null && args.Count == 1 &&
            (type == typeof(DateTime) || type == typeof(DateOnly) || type == typeof(TimeOnly))
            && method.DeclaringType == type)
            return TranslateAddition(instance, args[0], type, method.Name);
        if (method.DeclaringType == typeof(Convert) && args is [{ Type: var source }] && source == typeof(byte[]))
        {
            if (method.Name == nameof(Convert.ToHexString)) return Call("hex", type, args[0]);
            if (method.Name == nameof(Convert.ToHexStringLower)) return Call("lower", type, Call("hex", type, args[0]));
        }
        if (method.DeclaringType != typeof(string)) return null;
        if (method.Name == nameof(string.IsNullOrEmpty))
            return sql.OrElse(sql.IsNull(args[0]), sql.Equal(args[0], sql.Constant("")));
        if (method.Name == nameof(string.IsNullOrWhiteSpace))
        {
            const string whiteSpace = " \t\r\n\v\f\u0085\u00a0\u1680\u2000\u2001\u2002\u2003\u2004\u2005" +
                "\u2006\u2007\u2008\u2009\u200a\u2028\u2029\u202f\u205f\u3000";
            return sql.OrElse(sql.IsNull(args[0]),
                sql.Equal(Call("trim", typeof(string), args[0], sql.Constant(whiteSpace)), sql.Constant("")));
        }
        if (instance == null) return null;

        if (args.Count == 0)
        {
            var function = method.Name switch
            {
                nameof(string.ToLower) => "lower", nameof(string.ToUpper) => "upper",
                nameof(string.Trim) => "trim", nameof(string.TrimStart) => "ltrim",
                nameof(string.TrimEnd) => "rtrim", _ => null
            };
            return function == null ? null : Call(function, type, instance);
        }

        if (method.Name == nameof(string.Substring))
        {
            var start = sql.Add(args[0], sql.Constant(1));
            return args.Count == 1 ? Call("substr", type, instance, start) : Call("substr", type, instance, start, args[1]);
        }
        if (method.Name == nameof(string.Replace) && args.Count == 2 && args.All(a => a.Type == typeof(string)))
            return Call("replace", type, instance, args[0], args[1]);
        if (args is not [{ Type: var argumentType } pattern]) return null;
        if (argumentType == typeof(char)) pattern = sql.Convert(pattern, typeof(string));
        else if (argumentType != typeof(string)) return null;
        return method.Name switch
        {
            nameof(string.Contains) => sql.GreaterThan(Call("instr", typeof(int), instance, pattern), sql.Constant(0)),
            nameof(string.IndexOf) => sql.Subtract(Call("instr", typeof(int), instance, pattern), sql.Constant(1)),
            nameof(string.StartsWith) => sql.Equal(Call("instr", typeof(int), instance, pattern), sql.Constant(1)),
            nameof(string.EndsWith) => sql.Equal(Call("substr", typeof(string), instance,
                sql.Add(sql.Subtract(Call("length", typeof(int), instance), Call("length", typeof(int), pattern)),
                    sql.Constant(1))), pattern),
            _ => null
        };
    }

    private SqlExpression? Round(MethodInfo method, IReadOnlyList<SqlExpression> args)
    {
        var type = method.ReturnType;
        var hasMode = method.GetParameters()[^1].ParameterType == typeof(MidpointRounding);
        var mode = MidpointRounding.ToEven;
        if (hasMode)
        {
            if (args[^1] is not SqlConstantExpression { Value: MidpointRounding m }) return null;
            mode = m;
        }
        var digits = args.Count - (hasMode ? 1 : 0) == 1 ? sql.Constant(0) : args[1];
        var limit = type == typeof(decimal) ? 28 : type == typeof(float) ? 6 : 15;
        if (digits is not SqlConstantExpression { Value: int places } || places < 0 || places > limit) return null;
        var rounded = Call("round", type, args[0], digits);
        if (mode == MidpointRounding.AwayFromZero) return rounded;
        if (mode != MidpointRounding.ToEven) return null;

        // Native round breaks ties away from zero. A signed remainder of
        // +/- half a unit modulo two units is exactly a tie with an even
        // neighbor towards zero. Avoid scaling large decimals past MaxValue.
        SqlExpression remainder, half, even;
        if (type == typeof(decimal))
        {
            if (places == 28) return rounded;
            var unit = new decimal(1, 0, 0, false, (byte)places);
            remainder = sql.Modulo(args[0], sql.Convert(sql.Constant(unit * 2), type));
            half = sql.Convert(sql.Constant(unit / 2), type);
            even = sql.Subtract(args[0], remainder);
        }
        else
        {
            var factor = sql.Constant(Math.Pow(10, places));
            var scaled = sql.Multiply(args[0], factor);
            // SQL % truncates real operands to integers.
            var pairs = Call("trunc", type, sql.Divide(scaled, sql.Constant(2d)));
            remainder = sql.Subtract(scaled, sql.Multiply(pairs, sql.Constant(2d)));
            half = sql.Constant(0.5d);
            even = sql.Divide(sql.Subtract(scaled, remainder), factor);
        }
        var tie = sql.Equal(Call("abs", type, remainder), half);
        return sql.Case([new CaseWhenClause(tie, even)], rounded);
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
            SqlExpression ticks = sql.Add(sql.Convert(instance, typeof(long)), delta);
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
            : WithFraction(value, sql.Convert(instance, typeof(long)), type);
    }
}
