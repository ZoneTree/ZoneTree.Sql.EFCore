using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore.Query.Internal;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using static System.Linq.Expressions.Expression;

namespace ZoneTree.Sql.EFCore;

internal sealed class ZoneTreeShaperFactory(
    ShapedQueryCompilingExpressionVisitorDependencies dependencies,
    RelationalShapedQueryCompilingExpressionVisitorDependencies relational, ISqlExpressionFactory sql)
    : IShapedQueryCompilingExpressionVisitorFactory
{
    public ShapedQueryCompilingExpressionVisitor Create(QueryCompilationContext context)
        => new Visitor(dependencies, relational, context, sql);

    // Unknown shapes and split queries retain the original expression built by EF.
#pragma warning disable EF1001, EF9100
    private sealed class Visitor(ShapedQueryCompilingExpressionVisitorDependencies dependencies,
        RelationalShapedQueryCompilingExpressionVisitorDependencies relational, QueryCompilationContext context, ISqlExpressionFactory sql)
        : RelationalShapedQueryCompilingExpressionVisitor(dependencies, relational, context)
    {
        protected override Expression VisitExtension(Expression node)
        {
            if (node is ShapedQueryExpression { QueryExpression: SelectExpression { Tables.Count: > 1 } joined } shaped)
                node = shaped.UpdateQueryExpression(ApplyJoins.Rewrite(joined, sql));

            // Reject APPLY before EF compiles a collection shaper. Otherwise
            // an IQueryable projection can fail with a delegate type mismatch.
            // With identity resolution, let EF validate JSON materialization
            // first. The SQL generator also checks for unsupported APPLY.
            if (QueryCompilationContext.QueryTrackingBehavior != QueryTrackingBehavior.NoTrackingWithIdentityResolution &&
                node is ShapedQueryExpression { QueryExpression: SelectExpression { Tables: { Count: > 1 } tables } })
                for (int i = 1; i < tables.Count; i++)
                    if (tables[i] is CrossApplyExpression or OuterApplyExpression)
                        throw ZoneTreeQueryGenerator.UnsupportedApply(tables[i]);

            var original = base.VisitExtension(node);
            if (node is not ShapedQueryExpression { QueryExpression: SelectExpression select } query)
                return original;
            if (RawSqlReads.HasRawSource(select))
                return new RawSqlReads(Dependencies.CoreSingletonOptions.AreDetailedErrorsEnabled,
                    QueryCompilationContext.IsBuffering).Visit(original);
            if (QueryCompilationContext.IsBuffering) return original;

            var terminal = query.ResultCardinality != ResultCardinality.Enumerable;
            var outer = terminal ? original as MethodCallExpression : null;
            var source = terminal ? outer?.Arguments[0] : original;
            if (source is not MethodCallExpression call || call.Method.DeclaringType != typeof(SingleQueryingEnumerable)
                || call.Arguments is not [_, LambdaExpression { Type: var resolverType }, _, LambdaExpression shaper, _, _, _, _]
                || resolverType != typeof(RelationalCommandResolver))
                return original;

            var flat = IsProjection(query.ShaperExpression) && CanCompile(shaper);
            if (QueryCompilationContext.IsPrecompiling)
            {
                // EF emits both lambdas as C#. Keep its resolver, including any
                // branches for nullable parameters, and never compile a delegate here.
                if (!flat || outer == null || call.Arguments[2] is not ConstantExpression { Value: null })
                    return original;
                return Call(typeof(ZoneTreePrecompiledQuery), QueryCompilationContext.IsAsync
                        ? nameof(ZoneTreePrecompiledQuery.ReadAsync) : nameof(ZoneTreePrecompiledQuery.Read),
                    [shaper.ReturnType], [.. call.Arguments, Constant(query.ResultCardinality == ResultCardinality.SingleOrDefault)]);
            }
            if (!RuntimeFeature.IsDynamicCodeSupported) return original;

            var options = RelationalOptionsExtension.Extract(QueryCompilationContext.ContextOptions);
            var processor = RelationalDependencies.RelationalParameterBasedSqlProcessorFactory.Create(
                new RelationalParameterBasedSqlProcessorParameters(options.UseRelationalNulls, options.ParameterizedCollectionMode));
            var plan = new QueryPlan(select, processor, RelationalDependencies.QuerySqlGeneratorFactory);
            var args = call.Arguments.ToArray();
            args[1] = Constant(new RelationalCommandResolver(plan.Resolve));
            if (flat) args[3] = Constant(shaper.Compile(), shaper.Type);

            var enumerable = call.Update(null, args);
            if (outer == null)
            {
                if (!flat || QueryCompilationContext.IsAsync) return enumerable;
                return Call(typeof(NativeRange), nameof(NativeRange.Create), [shaper.ReturnType],
                    args[0], Constant(plan), args[3], args[4], args[5], args[6], args[7]);
            }
            var terminalArgs = outer.Arguments.ToArray();
            terminalArgs[0] = enumerable;
            var fallback = outer.Update(null, terminalArgs);
            if (!flat) return fallback;

            // Projection bindings only read the row. They never use an identity
            // map, include coordinator or the collection result context.
            var result = Variable(typeof(ZoneTreeCommand), "command");
            var resolve = Call(Constant(plan), nameof(QueryPlan.GetNativeCommand), null, args[0]);
            var execute = Call(typeof(NativeTerminal), QueryCompilationContext.IsAsync
                    ? nameof(NativeTerminal.ReadAsync) : nameof(NativeTerminal.Read),
                [shaper.ReturnType], args[0], result, args[3],
                Constant(query.ResultCardinality == ResultCardinality.SingleOrDefault), args[7]);
            return Block([result], Assign(result, resolve),
                Condition(ReferenceNotEqual(result, Constant(null, result.Type)), execute, fallback));
        }

        private static bool IsProjection(Expression expression) => expression switch
        {
            ProjectionBindingExpression => true,
            UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } u => IsProjection(u.Operand),
            NewExpression n => n.Arguments.All(IsProjection),
            MemberInitExpression m => IsProjection(m.NewExpression) &&
                m.Bindings.All(b => b is MemberAssignment a && IsProjection(a.Expression)),
            _ => false
        };

        private static bool CanCompile(LambdaExpression shaper)
        {
            var check = new RowCheck(shaper);
            check.Visit(shaper.Body);
            return check.Valid;
        }

        private sealed class RowCheck(LambdaExpression shaper) : ExpressionVisitor
        {
            public bool Valid { get; private set; } = true;

            public override Expression? Visit(Expression? node)
            {
                if (node?.NodeType == ExpressionType.Extension || node == shaper.Parameters[2] || node == shaper.Parameters[3])
                    Valid = false;
                return Valid ? base.Visit(node) : node;
            }
        }
    }
#pragma warning restore EF1001, EF9100
}
