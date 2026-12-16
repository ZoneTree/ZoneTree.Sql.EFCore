using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Xunit;

namespace ZoneTree.Sql.EFCore.Specifications;

// Run EF's migration chain in a fresh store per case. The upstream tests
// reset the database with EnsureDeleted, which is unsafe on a server.
public sealed class MigrationInfrastructure : MigrationsInfrastructureFixtureBase
{
    protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    protected override bool RecreateStore => true;
    protected override bool UsePooling => false;

#if NET11_0_OR_GREATER
    private static CancellationToken Token => TestContext.Current.CancellationToken;
#else
    private static CancellationToken Token => CancellationToken.None;
#endif

    private const string First = "00000000000001_Migration1";
    private static readonly string[] All = Enumerable.Range(1, 7).Select(i => $"0000000000000{i}_Migration{i}").ToArray();

    [Theory, InlineData(false), InlineData(true)]
    public async Task UpgradeAndDowngrade(bool async)
    {
        await using var context = CreateContext();
        var db = context.Database;
        var migrator = context.GetService<IMigrator>();
        async Task Migrate(string? target = null)
        {
            ResetCounts();
            if (async) await migrator.MigrateAsync(target, Token);
            else migrator.Migrate(target);
            Assert.Equal(async ? 0 : 1, SeedCallCount);
            Assert.Equal(async ? 1 : 0, SeedAsyncCallCount);
        }

        Assert.Equal(All, db.GetMigrations());
        await Migrate("Migration1");
        Assert.Equal(db.ProviderName, ActiveProvider);
        Assert.Equal([First], db.GetAppliedMigrations());
        await db.ExecuteSqlRawAsync("INSERT INTO Table1 (Id, Foo, Description) VALUES (1, 42, 'keep')", Token);
        await Migrate("Migration6");
        Assert.Equal(All[..6], await db.GetAppliedMigrationsAsync(Token));
        Assert.Equal(42, (await context.Foos.AsNoTracking().SingleAsync(Token)).Bar);
        await Migrate();
        await Migrate();
        Assert.Equal(All, db.GetAppliedMigrations());
        Assert.Empty(await db.GetPendingMigrationsAsync(Token));

        await Migrate(First);
        Assert.Equal([First], db.GetAppliedMigrations());
        Assert.Equal(42, db.SqlQueryRaw<int>("SELECT Foo AS Value FROM Table1").Single());
        await Migrate(Migration.InitialDatabase);
        Assert.Empty(db.GetAppliedMigrations());
        Assert.Equal(All, db.GetPendingMigrations());
        await Migrate();
        Assert.Empty(context.Foos);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task HistoryFailureRollsBackRenameAndAllowsRetry(bool async)
    {
        await using (var context = CreateContext())
        {
            var db = context.Database;
            await db.MigrateAsync(First, Token);
            await db.ExecuteSqlRawAsync("INSERT INTO Table1 (Id, Foo, Description) VALUES (1, 42, 'keep')", Token);
            // Force the history insert to fail after the column was renamed.
            await db.ExecuteSqlRawAsync("CREATE UNIQUE INDEX FailHistory ON __EFMigrationsHistory (ProductVersion)", Token);
            var error = async
                ? await Assert.ThrowsAsync<ZoneTreeSqlException>(() => db.MigrateAsync("Migration2", Token))
                : Assert.Throws<ZoneTreeSqlException>(() => db.Migrate("Migration2"));
            Assert.Equal(ZoneTreeSqlErrorCode.Constraint, error.Code);
            Assert.Null(db.CurrentTransaction);
        }

        await using var retry = CreateContext();
        Assert.Equal([First], await retry.Database.GetAppliedMigrationsAsync(Token));
        Assert.Equal(42, retry.Database.SqlQueryRaw<int>("SELECT Foo AS Value FROM Table1").Single());
        await retry.Database.ExecuteSqlRawAsync("DROP INDEX FailHistory", Token);
        await retry.Database.MigrateAsync(Token);
        Assert.Equal(All, await retry.Database.GetAppliedMigrationsAsync(Token));
        var row = await retry.Foos.SingleAsync(Token);
        Assert.Equal(42, row.Bar);
        Assert.Equal("keep", row.Description);
    }

    [Theory, InlineData(MigrationsSqlGenerationOptions.Default), InlineData(MigrationsSqlGenerationOptions.NoTransactions)]
    public async Task ExecuteScriptsInBothDirections(MigrationsSqlGenerationOptions options)
    {
        await using var context = CreateContext();
        var db = context.Database;
        var migrator = context.GetService<IMigrator>();
        await db.ExecuteSqlRawAsync(migrator.GenerateScript(toMigration: "Migration1", options: options), Token);
        Assert.Equal([First], db.GetAppliedMigrations());
        await db.ExecuteSqlRawAsync("INSERT INTO Table1 (Id, Foo, Description) VALUES (1, 42, 'keep')", Token);
        await db.ExecuteSqlRawAsync(migrator.GenerateScript(First, "Migration7", options), Token);
        Assert.Equal(All, db.GetAppliedMigrations());
        Assert.Equal(42, (await context.Foos.SingleAsync(Token)).Bar);
        await db.ExecuteSqlRawAsync(migrator.GenerateScript("Migration7", First, options), Token);
        Assert.Equal([First], db.GetAppliedMigrations());
        Assert.Equal(42, db.SqlQueryRaw<int>("SELECT Foo AS Value FROM Table1").Single());
        await db.ExecuteSqlRawAsync(migrator.GenerateScript(First, Migration.InitialDatabase, options), Token);
        Assert.Empty(db.GetAppliedMigrations());
    }
}
