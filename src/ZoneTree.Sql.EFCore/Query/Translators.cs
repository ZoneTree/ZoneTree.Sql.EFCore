using System.Linq.Expressions;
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

internal sealed partial class Translator(ISqlExpressionFactory sql) : IMethodCallTranslator, IMemberTranslator
{
    private SqlExpression Call(string function, Type type, params SqlExpression[] args)
        => sql.Function(function, args, nullable: true, argumentsPropagateNullability: args.Select(_ => true), type);

    public SqlExpression? Translate(SqlExpression? instance, MemberInfo member, Type returnType,
        IDiagnosticsLogger<DbLoggerCategory.Query> logger)
    {
        if (member.DeclaringType == typeof(string) && member.Name == nameof(string.Length))
            return Call("length", typeof(int), instance!);

        if (member.DeclaringType == typeof(DateTimeOffset) && member.Name == nameof(DateTimeOffset.UtcNow))
            return Call("strftime", returnType, sql.Constant("%Y-%m-%d %H:%M:%f+00:00"), sql.Constant("now"));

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
        else if (member.DeclaringType == typeof(TimeSpan) && instance != null)
            return DurationMember(instance, member.Name);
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
        if (member.Name == "Ticks") return TemporalTicks(sql, instance);
        if (member.Name == "DayNumber") return sql.Convert(instance, returnType);
        if (member.Name == nameof(DateTime.TimeOfDay))
            return sql.Convert(sql.Modulo(TemporalTicks(sql, instance), sql.Constant(TimeSpan.TicksPerDay)), typeof(TimeSpan));
        if (member.Name is "Millisecond" or "Microsecond" or "Nanosecond")
        {
            var ticks = TemporalTicks(sql, instance);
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
        if (method.DeclaringType == typeof(DbFunctionsExtensions) && method.Name == nameof(DbFunctionsExtensions.Random))
        {
            // Keep 53 random bits, all exactly representable as a double.
            var bits = sql.And(Call("random", typeof(long)), sql.Constant((1L << 53) - 1));
            return sql.Divide(sql.Convert(bits, type), sql.Constant((double)(1L << 53)));
        }
        if (method.DeclaringType == typeof(Guid) && method.Name == nameof(Guid.NewGuid))
        {
            SqlExpression Hex(int size) => Call("hex", typeof(string), Call("randomblob", typeof(byte[]), sql.Constant(size)));
            var version = sql.And(Call("random", typeof(long)), sql.Constant(0xfffL));
            var variant = sql.Or(sql.And(Call("random", typeof(long)), sql.Constant(0x3fffL)), sql.Constant(0x8000L));
            return sql.Convert(Call("printf", typeof(string), sql.Constant("%s-%s-4%03x-%04x-%s"),
                Hex(4), Hex(2), version, variant, Hex(6)), type);
        }
        if (method.DeclaringType == typeof(System.Text.RegularExpressions.Regex) && method.Name == "IsMatch" &&
            method.IsStatic && args.Count == 2)
            return Call("REGEXP", type, args[0], args[1]);
        if (method.DeclaringType == typeof(Enumerable) && method.Name == nameof(Enumerable.SequenceEqual)
            && args.Count == 2 && args.All(a => a.Type == typeof(byte[]) && a.TypeMapping?.ElementTypeMapping == null))
            return sql.Equal(args[0], args[1]);
        if (instance != null && method.Name == nameof(object.ToString) && args.Count == 0 &&
            !instance.Type.IsEnum && instance.TypeMapping?.Converter == null && Type.GetTypeCode(instance.Type) is
                TypeCode.Byte or TypeCode.SByte or TypeCode.Int16 or TypeCode.UInt16 or
                TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.Char)
            return sql.Coalesce(sql.Convert(instance, typeof(string)), sql.Constant(""));
        if ((method.DeclaringType == typeof(double) || method.DeclaringType == typeof(float)) &&
            args.Count == 1 && method.Name is "DegreesToRadians" or "RadiansToDegrees")
            return Call(method.Name == "DegreesToRadians" ? "radians" : "degrees", type, args[0]);
        if (args.Count == 1 && (method.DeclaringType == typeof(Convert) || method.Name == "Parse" && method.DeclaringType == type)
            && ConvertNumber(method, args[0]) is { } conversion)
            return conversion;
        if (method.DeclaringType == typeof(Math) || method.DeclaringType == typeof(MathF) ||
            method.DeclaringType == typeof(decimal))
        {
            if (method.Name == "Round") return Round(method, args);
            if (method.Name == "Log" && args.Count == 2)
                return sql.Divide(Call("ln", type, args[0]), Call("ln", type, args[1]));
            var name = method.Name switch
            {
                "Abs" => "abs", "Ceiling" => "ceil", "Floor" => "floor", "Truncate" => "trunc",
                "Sqrt" => "sqrt", "Pow" => "pow", "Exp" => "exp", "Sin" => "sin", "Cos" => "cos",
                "Tan" => "tan", "Log10" => "log10", "Log" when args.Count == 1 => "ln",
                "Acos" => "acos", "Asin" => "asin", "Atan" => "atan", "Atan2" => "atan2",
                "Cosh" => "cosh", "Sinh" => "sinh", "Tanh" => "tanh", "Log2" => "log2",
                "Acosh" => "acosh", "Asinh" => "asinh", "Atanh" => "atanh",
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

        if (instance != null && method.DeclaringType == typeof(DateTimeOffset))
        {
            if (method.Name == nameof(DateTimeOffset.ToOffset) && args[0] is SqlConstantExpression { Value: TimeSpan offset })
                return AtOffset(sql, instance, offset);
            if (method.Name is nameof(DateTimeOffset.ToUnixTimeSeconds) or nameof(DateTimeOffset.ToUnixTimeMilliseconds))
            {
                var unit = method.Name == nameof(DateTimeOffset.ToUnixTimeSeconds)
                    ? TimeSpan.TicksPerSecond : TimeSpan.TicksPerMillisecond;
                // Divide the non-negative tick count before subtracting the
                // epoch so instants before 1970 round towards minus infinity.
                var utc = TemporalTicks(sql, sql.Convert(instance, typeof(DateTime)));
                return sql.Subtract(sql.Divide(utc, sql.Constant(unit)), sql.Constant(DateTime.UnixEpoch.Ticks / unit));
            }
        }
        if (method.DeclaringType == typeof(DateOnly) && method.Name == nameof(DateOnly.ToDateTime) &&
            instance != null && args.Count == 1)
        {
            var day = sql.Convert(instance, typeof(string));
            var time = Call("time", typeof(string), args[0]);
            var whole = sql.Case([new CaseWhenClause(sql.AndAlso(sql.IsNotNull(day), sql.IsNotNull(time)),
                sql.Add(sql.Add(day, sql.Constant(" ")), time))], null);
            return WithFraction(whole, TemporalTicks(sql, args[0]), type);
        }
        if (method.DeclaringType == typeof(TimeOnly) && method.Name == nameof(TimeOnly.FromTimeSpan))
        {
            var ticks = TemporalTicks(sql, args[0]);
            var seconds = sql.Divide(ticks, sql.Constant(TimeSpan.TicksPerSecond));
            return WithFraction(Call("time", typeof(string), seconds, sql.Constant("unixepoch")), ticks, type);
        }
        if (method.DeclaringType == typeof(TimeOnly) && method.Name == nameof(TimeOnly.ToTimeSpan))
            return sql.Convert(TemporalTicks(sql, instance!), type);
        if (method.DeclaringType == typeof(DateOnly) && method.Name == nameof(DateOnly.FromDateTime))
            return sql.Convert(Call("date", typeof(string), args[0]), type);
        if (method.DeclaringType == typeof(TimeOnly) && method.Name == nameof(TimeOnly.FromDateTime))
            return WithFraction(Call("time", typeof(string), args[0]), TemporalTicks(sql, args[0]), type);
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
        if (method.Name == nameof(string.Replace) && args.Count == 2 && args.All(a => IsText(a.Type)))
        {
            // An empty input must not reach replace on older engine revisions.
            return sql.Case([new CaseWhenClause(sql.Equal(instance, sql.Constant("")), sql.Constant(""))],
                Call("replace", type, instance, Text(args[0]), Text(args[1])));
        }
        if (method.Name == nameof(string.IndexOf) && args.Count == 2 && args[1].Type == typeof(int) && IsText(args[0].Type))
        {
            var tail = Call("substr", typeof(string), instance, sql.Add(args[1], sql.Constant(1)));
            var match = Call("instr", typeof(int), tail, Text(args[0]));
            return sql.Case([new CaseWhenClause(sql.Equal(match, sql.Constant(0)), sql.Constant(-1))],
                sql.Add(args[1], sql.Subtract(match, sql.Constant(1))));
        }
        if (args.Count == 1 && method.Name is nameof(string.Trim) or nameof(string.TrimStart) or nameof(string.TrimEnd))
        {
            var chars = args[0] switch
            {
                SqlConstantExpression { Value: char[] array } => sql.Constant(new string(array)),
                { Type: var t } when t == typeof(char) => Text(args[0]),
                _ => null
            };
            if (chars != null)
            {
                var function = method.Name switch { "TrimStart" => "ltrim", "TrimEnd" => "rtrim", _ => "trim" };
                return chars is SqlConstantExpression { Value: "" } ? Call(function, type, instance)
                    : Call(function, type, instance, chars);
            }
        }
        static bool IsText(Type t) => t == typeof(string) || t == typeof(char);
        SqlExpression Text(SqlExpression value) => value.Type == typeof(char) ? sql.Convert(value, typeof(string)) : value;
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
        return RoundNumber(args[0], type, digits, mode);
    }

    private SqlExpression? ConvertNumber(MethodInfo method, SqlExpression input)
    {
        var type = method.ReturnType;
        if (input is SqlUnaryExpression { OperatorType: ExpressionType.Convert } box
            && box.Type == typeof(object))
            input = box.Operand;
        if (input.Type.IsEnum || type.IsEnum || input.TypeMapping?.Converter != null) return null;
        if (method.Name == "Parse" && !Numeric(type)) return null;

        static bool Numeric(Type type) => Type.GetTypeCode(type) is TypeCode.Byte or TypeCode.Int16
            or TypeCode.Int32 or TypeCode.Int64 or TypeCode.Single or TypeCode.Double or TypeCode.Decimal;
        var boxed = method.DeclaringType == typeof(Convert) && method.GetParameters()[0].ParameterType == typeof(object);
        if (method.Name == nameof(Convert.ToString))
        {
            if (input.Type == typeof(bool))
                return sql.Case([new CaseWhenClause(sql.IsNull(input), sql.Constant("")),
                    new CaseWhenClause(input, sql.Constant("True"))], sql.Constant("False"));
            if (input.Type != typeof(string) && input.Type != typeof(DateTime) && !Numeric(input.Type)) return null;
            var text = input.Type == typeof(string) ? input : sql.Convert(input, type);
            return boxed ? sql.Coalesce(text, sql.Constant("")) : text;
        }

        // A SQL numeric cast accepts invalid text. Only fold parsing when
        // the text comes from an integer conversion in this expression.
        if (input is SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: var from }
            && type != typeof(bool) && input.Type == typeof(string) && Type.GetTypeCode(from.Type) is TypeCode.Byte or TypeCode.Int16
                or TypeCode.Int32 or TypeCode.Int64)
            input = from;
        else if (method.Name == "Parse") return null;
        if (!Numeric(input.Type) && input.Type != typeof(bool) || !Numeric(type) && type != typeof(bool))
            return null;

        // The object overloads of Convert map null to the target default.
        // Coalesce before comparing with zero, since EF compensates NULL != 0.
        if (boxed) input = sql.Coalesce(input, sql.Constant(Convert.ChangeType(0, input.Type)));
        if (input.Type == type) return input;
        if (type == typeof(decimal) && input.Type == typeof(float))
        {
            // REAL holds a widened Single. Convert.ToDecimal(Single) keeps
            // seven significant digits, independent of the decimal scale.
            var rounded = Call("printf", typeof(string), sql.Constant("%.7g"), input);
            return sql.Case([new CaseWhenClause(sql.IsNotNull(input), sql.Convert(rounded, type))], null);
        }
        if (type == typeof(bool))
            return sql.NotEqual(input, sql.Constant(Convert.ChangeType(0, input.Type)));
        if (Type.GetTypeCode(type) is TypeCode.Byte or TypeCode.Int16 or TypeCode.Int32 or TypeCode.Int64
            && Type.GetTypeCode(input.Type) is TypeCode.Decimal or TypeCode.Double or TypeCode.Single)
            input = RoundNumber(input, input.Type, sql.Constant(0), MidpointRounding.ToEven)!;
        return sql.Convert(input, type);
    }

    private SqlExpression? RoundNumber(SqlExpression value, Type type, SqlExpression digits, MidpointRounding mode)
    {
        var limit = type == typeof(decimal) ? 28 : type == typeof(float) ? 6 : 15;
        if (digits is not SqlConstantExpression { Value: int places } || places < 0 || places > limit) return null;
        var rounded = Call("round", type, value, digits);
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
            remainder = sql.Modulo(value, sql.Convert(sql.Constant(unit * 2), type));
            half = sql.Convert(sql.Constant(unit / 2), type);
            even = sql.Subtract(value, remainder);
        }
        else
        {
            var factor = sql.Constant(Math.Pow(10, places));
            var scaled = sql.Multiply(value, factor);
            // SQL % truncates real operands to integers.
            var pairs = Call("trunc", type, sql.Divide(scaled, sql.Constant(2d)));
            remainder = sql.Subtract(scaled, sql.Multiply(pairs, sql.Constant(2d)));
            half = sql.Constant(0.5d);
            even = sql.Divide(sql.Subtract(scaled, remainder), factor);
        }
        var tie = sql.Equal(Call("abs", type, remainder), half);
        return sql.Case([new CaseWhenClause(tie, even)], rounded);
    }
}
