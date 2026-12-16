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

// EF's diagnostic listener subscribes process-wide. Keep it out of other
// fixtures so it cannot change the path used by unrelated queries.
[CollectionDefinition(nameof(DiagnosticListeners), DisableParallelization = true)]
public sealed class DiagnosticListeners;

public sealed class DiagnosticStore<TSuite> : InterceptionStore<TSuite>
{
    protected override bool ShouldSubscribeToDiagnosticListener => true;
}

public sealed class TransactionInterceptors(InterceptionStore<TransactionInterceptors> fixture)
    : TransactionInterceptionTestBase(fixture), IClassFixture<InterceptionStore<TransactionInterceptors>>;

[Collection(nameof(DiagnosticListeners))]
public sealed class TransactionDiagnostics(DiagnosticStore<TransactionDiagnostics> fixture)
    : TransactionInterceptionTestBase(fixture), IClassFixture<DiagnosticStore<TransactionDiagnostics>>;

public sealed class SaveChangesInterceptors(InterceptionStore<SaveChangesInterceptors> fixture)
    : SaveChangesInterceptionTestBase(fixture), IClassFixture<InterceptionStore<SaveChangesInterceptors>>;

[Collection(nameof(DiagnosticListeners))]
public sealed class SaveChangesDiagnostics(DiagnosticStore<SaveChangesDiagnostics> fixture)
    : SaveChangesInterceptionTestBase(fixture), IClassFixture<DiagnosticStore<SaveChangesDiagnostics>>;

public sealed class CommandInterceptors(InterceptionStore<CommandInterceptors> fixture)
    : CommandInterceptionTestBase(fixture), IClassFixture<InterceptionStore<CommandInterceptors>>;

[Collection(nameof(DiagnosticListeners))]
public sealed class CommandDiagnostics(DiagnosticStore<CommandDiagnostics> fixture)
    : CommandInterceptionTestBase(fixture), IClassFixture<DiagnosticStore<CommandDiagnostics>>;

public sealed class QueryExpressionInterceptors(InterceptionStore<QueryExpressionInterceptors> fixture)
    : QueryExpressionInterceptionTestBase(fixture), IClassFixture<InterceptionStore<QueryExpressionInterceptors>>;

[Collection(nameof(DiagnosticListeners))]
public sealed class QueryExpressionDiagnostics(DiagnosticStore<QueryExpressionDiagnostics> fixture)
    : QueryExpressionInterceptionTestBase(fixture), IClassFixture<DiagnosticStore<QueryExpressionDiagnostics>>;

public sealed class MaterializationInterceptors(NonSharedFixture fixture)
    : MaterializationInterceptionTestBase<MaterializationInterceptors.Context>(fixture)
{
    public override Task Intercept_query_materialization_with_owned_types_projecting_collection(bool async, bool usePooling)
        => QueryAssertions.RequiresApply(
            () => base.Intercept_query_materialization_with_owned_types_projecting_collection(async, usePooling), "OUTER");

    public sealed class Context(DbContextOptions options) : LibraryContext(options)
    {
        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);
            builder.Entity<TestEntity30244>().OwnsMany(e => e.Settings, b => b.ToJson());
        }
    }

#if NET10_0
    protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
#else
    protected override ITestStoreFactory NonSharedTestStoreFactory => StoreFactory.Instance;

    protected override DbContextOptionsBuilder AddNonSharedOptions(DbContextOptionsBuilder builder)
        => base.AddNonSharedOptions(builder)
            .ConfigureWarnings(w => w.Log(RelationalEventId.OwnedEntityMappedToJsonCollectionWarning));
#endif
}

public abstract class ConnectionSuite(InterceptionTestBase.InterceptionFixtureBase fixture)
    : ConnectionInterceptionTestBase(fixture)
{
    protected override DbContextOptionsBuilder ConfigureProvider(DbContextOptionsBuilder builder)
        => StoreFactory.Server
            ? builder.UseZoneTreeSqlServer(((RelationalTestStore)Fixture.TestStore).ConnectionString, StoreFactory.Configure)
            : builder.UseZoneTreeSql("Data Source=:memory:", StoreFactory.Configure);

    protected override BadUniverseContext CreateBadUniverse(DbContextOptionsBuilder builder)
    {
        if (StoreFactory.Server)
        {
            var server = ((RelationalTestStore)Fixture.TestStore).ConnectionString;
            builder.UseZoneTreeSqlServer(server.Replace("Database=main", "Database=missing"), StoreFactory.Configure);
        }
        else
            builder.UseZoneTreeSql($"Data Source={Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))};Mode=ReadOnly", StoreFactory.Configure);
        return new BadUniverseContext(builder.Options);
    }
}

public sealed class ConnectionInterceptors(InterceptionStore<ConnectionInterceptors> fixture)
    : ConnectionSuite(fixture), IClassFixture<InterceptionStore<ConnectionInterceptors>>;

[Collection(nameof(DiagnosticListeners))]
public sealed class ConnectionDiagnostics(DiagnosticStore<ConnectionDiagnostics> fixture)
    : ConnectionSuite(fixture), IClassFixture<DiagnosticStore<ConnectionDiagnostics>>;
