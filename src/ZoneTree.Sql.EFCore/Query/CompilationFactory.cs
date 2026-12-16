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
    }
}
#pragma warning restore EF9100
