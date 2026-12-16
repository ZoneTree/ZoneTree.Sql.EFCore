using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ZoneTree.Sql.EFCore.Specifications;

// Use a different database per suite. The diagnostic listener and
// interceptor service registrations are scoped to that suite's fixture.
public class InterceptionStore<TSuite> : InterceptionTestBase.InterceptionFixtureBase
{
    protected override string StoreName => typeof(TSuite).Name;
    protected override bool ShouldSubscribeToDiagnosticListener => false;
    protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;

    protected override IServiceCollection InjectInterceptors(IServiceCollection services, IEnumerable<IInterceptor> interceptors)
        => base.InjectInterceptors(services.AddEntityFrameworkZoneTreeSql(), interceptors);
}

public sealed class DiagnosticStore<TSuite> : InterceptionStore<TSuite>
{
    protected override bool ShouldSubscribeToDiagnosticListener => true;
}

public sealed class TransactionInterceptors(InterceptionStore<TransactionInterceptors> fixture)
    : TransactionInterceptionTestBase(fixture), IClassFixture<InterceptionStore<TransactionInterceptors>>;

public sealed class TransactionDiagnostics(DiagnosticStore<TransactionDiagnostics> fixture)
    : TransactionInterceptionTestBase(fixture), IClassFixture<DiagnosticStore<TransactionDiagnostics>>;

public sealed class SaveChangesInterceptors(InterceptionStore<SaveChangesInterceptors> fixture)
    : SaveChangesInterceptionTestBase(fixture), IClassFixture<InterceptionStore<SaveChangesInterceptors>>;

public sealed class SaveChangesDiagnostics(DiagnosticStore<SaveChangesDiagnostics> fixture)
    : SaveChangesInterceptionTestBase(fixture), IClassFixture<DiagnosticStore<SaveChangesDiagnostics>>;

public sealed class CommandInterceptors(InterceptionStore<CommandInterceptors> fixture)
    : CommandInterceptionTestBase(fixture), IClassFixture<InterceptionStore<CommandInterceptors>>;

public sealed class CommandDiagnostics(DiagnosticStore<CommandDiagnostics> fixture)
    : CommandInterceptionTestBase(fixture), IClassFixture<DiagnosticStore<CommandDiagnostics>>;
