using System.Data.Common;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using ZoneTree.Sql.Client;
using ZoneTree.Sql.Server;

namespace ZoneTree.Sql.EFCore.Specifications;

// EF translates these correlated selections to APPLY, which ZoneTree does
// not implement. Assert the exact unsupported operation for each query shape.
internal static class QueryAssertions
{
    internal static async Task RequiresApply(Func<Task> query, string kind)
        => Assert.Equal($"ZoneTree.Sql does not support {kind} APPLY.",
            (await Assert.ThrowsAsync<NotSupportedException>(query)).Message);
}

internal sealed class StoreFactory : RelationalTestStoreFactory
{
    internal static readonly StoreFactory Instance = new();
    internal static readonly bool Server = Flag("ZONETREE_SPEC_SERVER", false);
    internal static readonly bool Native = Flag("ZONETREE_SPEC_NATIVE", true);

    private static bool Flag(string name, bool fallback)
        => Environment.GetEnvironmentVariable(name) switch
        {
            null => fallback,
            "1" => true,
            "0" => false,
            _ => throw new InvalidOperationException($"Set {name} to 0 or 1.")
        };

    internal static void Configure(ZoneTreeSqlDbContextOptionsBuilder options)
        => options.UseNativeQueries(Native).UseQuerySplittingBehavior(QuerySplittingBehavior.SingleQuery);

    // TestSqlLoggerFactory normally captures every command even when the
    // fixture did not request it. Command logging disables native readers.
    public override ListLoggerFactory CreateListLoggerFactory(Func<string, bool> shouldLogCategory)
        => Native && !shouldLogCategory(DbLoggerCategory.Database.Command.Name)
            ? new NativeLoggerFactory(shouldLogCategory)
            : base.CreateListLoggerFactory(shouldLogCategory);

    private sealed class NativeLoggerFactory(Func<string, bool> shouldLogCategory) : TestSqlLoggerFactory(shouldLogCategory)
    {
        public override ILogger CreateLogger(string categoryName)
            => categoryName == DbLoggerCategory.Database.Command.Name ? NullLogger.Instance : base.CreateLogger(categoryName);
    }

    public override TestStore Create(string storeName) => new Store(storeName, false);
    public override TestStore GetOrCreate(string storeName) => new Store(storeName, true);

    public override IServiceCollection AddProviderServices(IServiceCollection services)
        => services.AddEntityFrameworkZoneTreeSql();

    private sealed class Store : RelationalTestStore
    {
        private bool _initialized;
        private ZoneTreeSqlConnection? _anchor;
        private ZoneTreeSqlServer? _server;
        private ZoneTreeSqlDatabase? _database;

        public Store(string name, bool shared)
            : this(name, shared, Open(name)) { }

        private Store(string name, bool shared, (DbConnection Connection, ZoneTreeSqlServer? Server, ZoneTreeSqlDatabase? Database) host)
            : base(name, shared, host.Connection)
        {
            _server = host.Server;
            _database = host.Database;
        }

        private static (DbConnection, ZoneTreeSqlServer?, ZoneTreeSqlDatabase?) Open(string name)
        {
            if (!Server)
            {
                var local = name is nameof(Transactions) or nameof(EntitySql)
                    ? $"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared"
                    : "Data Source=:memory:";
                return (new ZoneTreeSqlConnection(local), null, null);
            }

            var (connection, server, database) = StartServer();
            return (new ZoneTreeSqlClientConnection(connection), server, database);
        }

        private static (string Connection, ZoneTreeSqlServer Server, ZoneTreeSqlDatabase Database) StartServer()
        {
            var db = ZoneTreeSqlDatabase.OpenInMemory();
            var options = new ZoneTreeSqlServerOptions();
            options.EndPoints.Add(new IPEndPoint(IPAddress.Loopback, 0));
            options.Databases["main"] = db;
            var server = ZoneTreeSqlServer.StartAsync(options).AsTask().GetAwaiter().GetResult();
            var port = ((IPEndPoint)server.LocalEndPoints[0]).Port;
            return ($"Server=127.0.0.1;Port={port};Database=main;Pooling=false", server, db);
        }

        public override DbContextOptionsBuilder AddProviderOptions(DbContextOptionsBuilder builder)
            => Connection is ZoneTreeSqlConnection local
                ? builder.UseZoneTreeSql(local, Configure)
                : builder.UseZoneTreeSqlServer((ZoneTreeSqlClientConnection)Connection, Configure);

        protected override async Task InitializeAsync(Func<DbContext> createContext, Func<DbContext, Task>? seed,
            Func<DbContext, Task>? clean)
        {
            // The non-shared suites reuse a test store for unrelated models.
            // Retain the connection object already captured by the context factory.
            if (!Shared && _initialized)
                await ResetDatabaseAsync();
            // FromSql tests explicitly close and reopen the connection.
            if (!_initialized && Name == nameof(EntitySql) && Connection is ZoneTreeSqlConnection)
            {
                _anchor = new ZoneTreeSqlConnection(ConnectionString);
                await _anchor.OpenAsync();
            }
            _initialized = true;
            await OpenConnectionAsync();
            await using var context = createContext();
            if (clean != null) await clean(context);
            // The migrations fixture must start with an empty catalog.
            if (context is not Microsoft.EntityFrameworkCore.Migrations.MigrationsInfrastructureFixtureBase.MigrationsContext)
                await context.Database.EnsureCreatedAsync();
            if (seed != null) await seed(context);
        }

        // EF's snapshot tests apply unrelated migrations in a shared fixture.
        // Reset only the private in-memory database owned by this test store.
#if NET10_0
        public override Task CleanAsync(DbContext context)
            => Name == nameof(MigrationModels) ? ReopenAsync() : base.CleanAsync(context);
#else
        public override Task CleanAsync(DbContext context, bool createTables = true)
            => Name == nameof(MigrationModels) ? ReopenAsync() : base.CleanAsync(context, createTables);
#endif

        private async Task ReopenAsync()
        {
            await ResetDatabaseAsync();
            await OpenConnectionAsync();
        }

        private async Task ResetDatabaseAsync()
        {
            await Connection.CloseAsync();
            if (_server != null)
            {
                await _server.DisposeAsync();
                _database!.Dispose();
                (Connection.ConnectionString, _server, _database) = StartServer();
            }
        }

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            if (_anchor != null) await _anchor.DisposeAsync();
            if (_server != null) await _server.DisposeAsync();
            _database?.Dispose();
        }
    }
}

public sealed class MusicStore(MusicStore.FixtureType fixture) : MusicStoreTestBase<MusicStore.FixtureType>(fixture)
{
    [Fact]
    public void ConfiguredReaderIsUsedAfterDiagnosticsWarmup()
    {
        using var context = CreateContext();
        var command = context.GetService<IRelationalCommandBuilderFactory>().Create().Append("SELECT 1").Build();
        var parameters = new RelationalCommandParameterObject(context.GetService<IRelationalConnection>(),
            null, null, context, context.GetService<IRelationalCommandDiagnosticsLogger>(), CommandSource.LinqQuery);

        // EF probes command and reader diagnostics on first use.
        using (var first = command.ExecuteReader(parameters))
            Assert.True(first.Read());

        using var next = command.ExecuteReader(parameters);
        var expected = StoreFactory.Native
            ? StoreFactory.Server ? "ServerReader" : "EmbeddedReader"
            : StoreFactory.Server ? "ZoneTreeSqlClientDataReader" : "ZoneTreeSqlDataReader";
        Assert.Equal(expected, next.DbDataReader.GetType().Name);
        Assert.True(next.Read());
        Assert.Equal(1, next.DbDataReader.GetInt32(0));
    }

    public sealed class FixtureType : MusicStoreFixtureBase
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    }
}

public sealed class ConferencePlanner(ConferencePlanner.FixtureType fixture)
    : ConferencePlannerTestBase<ConferencePlanner.FixtureType>(fixture)
{
    protected override void UseTransaction(DatabaseFacade facade, IDbContextTransaction transaction)
        => facade.UseTransaction(transaction.GetDbTransaction());

    public sealed class FixtureType : ConferencePlannerFixtureBase
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    }
}

public sealed class FieldAccess(FieldAccess.FixtureType fixture) : FieldMappingTestBase<FieldAccess.FixtureType>(fixture)
{
    protected override void UseTransaction(DatabaseFacade facade, IDbContextTransaction transaction)
        => facade.UseTransaction(transaction.GetDbTransaction());

    public sealed class FixtureType : FieldMappingFixtureBase
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    }
}

public sealed class ConvertedKeys(ConvertedKeys.FixtureType fixture)
    : KeysWithConvertersTestBase<ConvertedKeys.FixtureType>(fixture)
{
    public sealed class FixtureType : KeysWithConvertersFixtureBase
    {
#if NET10_0
        // EF 10 treats the suite's enumerable key wrappers as collections.
        public override DbContextOptionsBuilder AddOptions(DbContextOptionsBuilder builder)
            => base.AddOptions(builder).ConfigureWarnings(w => w.Log(Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.CollectionWithoutComparer));
#endif
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    }
}
