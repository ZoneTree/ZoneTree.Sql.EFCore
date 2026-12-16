using System.Linq.Expressions;

namespace ZoneTree.Sql.EFCore;

#pragma warning disable EF9100
internal sealed class CompilationFactory(QueryCompilationContextDependencies dependencies,
    RelationalQueryCompilationContextDependencies relational) : IQueryCompilationContextFactory
{
    public QueryCompilationContext Create(bool async) => new Context(dependencies, relational, async, false);
    public QueryCompilationContext CreatePrecompiled(bool async) => new Context(dependencies, relational, async, true);

    private sealed class Context(QueryCompilationContextDependencies dependencies,
        RelationalQueryCompilationContextDependencies relational, bool async, bool precompiling)
        : RelationalQueryCompilationContext(dependencies, relational, async, precompiling)
    {
        public override bool SupportsPrecompiledQuery => true;

        public override Expression<Func<QueryContext, TResult>> CreateQueryExecutorExpression<TResult>(Expression query)
        {
            // Validate the requested result before navigation expansion turns
            // ordinary collection projections into intermediate queryables.
            var result = typeof(TResult);
            if (result.IsGenericType && result.GetGenericTypeDefinition() is var sequence &&
                (sequence == typeof(IEnumerable<>) || sequence == typeof(IAsyncEnumerable<>)) &&
                result.GetGenericArguments() is [var element] && typeof(IQueryable).IsAssignableFrom(element))
                throw new InvalidOperationException(CoreStrings.QueryInvalidMaterializationType(
                    ExpressionPrinter.Print(query), element.ShortDisplayName()));

            return base.CreateQueryExecutorExpression<TResult>(query);
        }
    }
}
#pragma warning restore EF9100
