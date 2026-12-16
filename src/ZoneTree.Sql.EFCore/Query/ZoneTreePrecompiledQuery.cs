using System.ComponentModel;
using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore.Query.Internal;
using Microsoft.EntityFrameworkCore.Storage.Internal;
using static System.Linq.Expressions.Expression;

namespace ZoneTree.Sql.EFCore;

#pragma warning disable EF1001, EF9100, EF9101
// EF reconstructs a plain RelationalCommand in generated code, bypassing
// CommandBuilderFactory. Preserve the mapping expression while it is still
// available. Leave unfamiliar constructors and non-query constants alone.
internal sealed class CommandConstantFactory(LiftableConstantExpressionDependencies dependencies,
    RelationalLiftableConstantExpressionDependencies relational)
    : RelationalLiftableConstantFactory(dependencies, relational)
{
    public override LiftableConstantExpression CreateLiftableConstant(object? originalValue,
        Expression<Func<RelationalMaterializerLiftableConstantContext, object>> resolverExpression,
        string variableName, Type type)
    {
        if (type == typeof(IRelationalCommandTemplate)
            && resolverExpression.Body is NewExpression { Type: var commandType, Arguments:
                [var dependencies, var sql, var logSql, NewArrayExpression { NodeType: ExpressionType.NewArrayInit } parameters] }
            && commandType == typeof(RelationalCommand))
        {
            var bindings = new Expression[parameters.Expressions.Count];
            for (var i = 0; i < bindings.Length; i++)
            {
                if (parameters.Expressions[i] is not NewExpression { Type: var parameterType, Arguments:
                        [var key, var name, var mapping, var nullable, ConstantExpression { Value: ParameterDirection.Input }] }
                    || parameterType != typeof(TypeMappedRelationalParameter))
                    return base.CreateLiftableConstant(originalValue, resolverExpression, variableName, type);
                bindings[i] = Call(typeof(ZoneTreePrecompiledQuery), nameof(ZoneTreePrecompiledQuery.Parameter),
                    null, key, name, mapping, nullable);
            }
            var command = Call(typeof(ZoneTreePrecompiledQuery), nameof(ZoneTreePrecompiledQuery.Command),
                null, dependencies, sql, logSql, parameters.Update(bindings));
            resolverExpression = resolverExpression.Update(command, resolverExpression.Parameters);
        }
        return base.CreateLiftableConstant(originalValue, resolverExpression, variableName, type);
    }
}

/// <summary>Runtime entry points for the C# emitted by EF's query precompiler.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class ZoneTreePrecompiledQuery
{
    // EF generates Lambda(Convert(closure.field, object)).Compile(true).Invoke().
    // A direct field read performs the same boxing. Properties, conversions,
    // nested expressions and arbitrary user code need EF's normal evaluator.
    public static Func<object?> Evaluate(Expression<Func<object?>> lambda, bool preferInterpretation)
    {
        if (preferInterpretation && lambda.Body is UnaryExpression
            {
                NodeType: ExpressionType.Convert, Method: null, Type: var target,
                Operand: MemberExpression { Member: FieldInfo { IsStatic: false } field,
                    Expression: ConstantExpression { Value: { } closure } }
            } && target == typeof(object))
            return () => field.GetValue(closure);

        return lambda.Compile(preferInterpretation);
    }

    public static IRelationalCommandTemplate Command(RelationalCommandBuilderDependencies dependencies,
        string sql, string logSql, IRelationalParameter[] parameters)
        => new ZoneTreeCommand(dependencies, sql, logSql, parameters);

    public static IRelationalParameter Parameter(string key, string name, RelationalTypeMapping mapping, bool? nullable)
        => mapping.ElementTypeMapping == null
            ? new QueryParameter(key, name, mapping, nullable, collection: false)
            : new TypeMappedRelationalParameter(key, name, mapping, nullable);

    public static T Read<T>(RelationalQueryContext context, RelationalCommandResolver resolve,
        IReadOnlyList<ReaderColumn?>? columns,
        Func<QueryContext, DbDataReader, ResultContext, SingleQueryResultCoordinator, T> shape,
        Type contextType, bool standAlone, bool detailedErrors, bool threadChecks, bool orDefault)
    {
        if (QueryPlan.CanExecuteDirectly(context) && resolve(context.Parameters) is ZoneTreeCommand { CanBind: true } command)
            return NativeTerminal.Read(context, command, shape, orDefault, threadChecks);

        var rows = SingleQueryingEnumerable.Create(context, resolve, columns, shape, contextType,
            standAlone, detailedErrors, threadChecks);
        return orDefault ? rows.SingleOrDefault()! : rows.Single();
    }

    public static Task<T> ReadAsync<T>(RelationalQueryContext context, RelationalCommandResolver resolve,
        IReadOnlyList<ReaderColumn?>? columns,
        Func<QueryContext, DbDataReader, ResultContext, SingleQueryResultCoordinator, T> shape,
        Type contextType, bool standAlone, bool detailedErrors, bool threadChecks, bool orDefault)
    {
        if (QueryPlan.CanExecuteDirectly(context) && resolve(context.Parameters) is ZoneTreeCommand { CanBind: true } command)
            return NativeTerminal.ReadAsync(context, command, shape, orDefault, threadChecks);

        var rows = SingleQueryingEnumerable.Create(context, resolve, columns, shape, contextType,
            standAlone, detailedErrors, threadChecks);
        return orDefault
            ? ShapedQueryCompilingExpressionVisitor.SingleOrDefaultAsync(rows, context.CancellationToken)!
            : ShapedQueryCompilingExpressionVisitor.SingleAsync(rows, context.CancellationToken);
    }
}
#pragma warning restore EF1001, EF9100, EF9101
