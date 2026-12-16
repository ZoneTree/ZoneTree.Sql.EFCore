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

        if (member.DeclaringType != typeof(DateOnly) && member.DeclaringType != typeof(TimeOnly) &&
            member.DeclaringType != typeof(DateTime)) return null;

        if (instance == null)
            return member.Name switch
            {
                nameof(DateTime.UtcNow) => Call("datetime", returnType, sql.Constant("now")),
                nameof(DateTime.Now) => Call("datetime", returnType, sql.Constant("now"), sql.Constant("localtime")),
                nameof(DateTime.Today) => Call("date", returnType, sql.Constant("now"), sql.Constant("localtime")),
                _ => null
            };

        var format = member.Name switch
        {
            "Year" => "%Y", "Month" => "%m", "Day" => "%d", "Hour" => "%H",
            "Minute" => "%M", "Second" => "%S", "DayOfYear" => "%j", "DayOfWeek" => "%w",
            _ => null
        };
        if (format != null)
            return sql.Convert(Call("strftime", typeof(string), sql.Constant(format), instance), returnType);
        if (member.Name == nameof(DateTime.Millisecond))
            return sql.Convert(Call("substr", typeof(string),
                Call("strftime", typeof(string), sql.Constant("%f"), instance), sql.Constant(4)), typeof(int));
        return member.Name == nameof(DateTime.Date) ? Call("date", returnType, instance) : null;
    }

    public SqlExpression? Translate(SqlExpression? instance, MethodInfo method, IReadOnlyList<SqlExpression> args,
        IDiagnosticsLogger<DbLoggerCategory.Query> logger)
    {
        var type = method.ReturnType;
        if (method.DeclaringType == typeof(Math) || method.DeclaringType == typeof(MathF) ||
            method.DeclaringType == typeof(decimal))
        {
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
            return Call("substr", type, args[0], sql.Constant(method.Name == nameof(Enumerable.FirstOrDefault) ? 1 : -1),
                sql.Constant(1));

        if (method.DeclaringType == typeof(DateOnly) && method.Name == nameof(DateOnly.FromDateTime))
            return sql.Convert(Call("date", typeof(string), args[0]), type);
        if (method.DeclaringType == typeof(TimeOnly) && method.Name == nameof(TimeOnly.FromDateTime))
            return sql.Convert(Call("time", typeof(string), args[0], sql.Constant("subsec")), type);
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

    private SqlExpression? TranslateAddition(SqlExpression instance, SqlExpression amount, Type type, string method)
    {
        var unit = method switch
        {
            "AddYears" => " years", "AddMonths" => " months", "AddDays" => " days",
            "AddHours" => " hours", "AddMinutes" => " minutes", "AddSeconds" => " seconds",
            "AddMilliseconds" => " seconds", _ => null
        };
        if (unit == null) return null;
        if (method == "AddMilliseconds") amount = sql.Divide(amount, sql.Constant(1000d));
        var modifier = sql.Add(sql.Convert(amount, typeof(string)), sql.Constant(unit));
        // Clamp month-end dates as in .NET. Preserve milliseconds for clock values.
        var function = type == typeof(DateOnly) ? "date" : type == typeof(TimeOnly) ? "time" : "datetime";
        var value = type == typeof(DateOnly)
            ? Call(function, typeof(string), instance, modifier, sql.Constant("floor"))
            : Call(function, typeof(string), instance, modifier, sql.Constant("floor"), sql.Constant("subsec"));
        return sql.Convert(value, type);
    }
}
