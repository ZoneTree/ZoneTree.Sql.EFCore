using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using NUnit.Framework;

namespace ZoneTree.Sql.EFCore.Tests;

public partial class ProviderTests
{
    private DbContextOptions<T> MigrationOptions<T>() where T : DbContext
    {
        var builder = new DbContextOptionsBuilder<T>();
        if (server) builder.UseZoneTreeSqlServer(_connection, b => b.UseNativeQueries(native));
        else builder.UseZoneTreeSql(_connection, b => b.UseNativeQueries(native));
        return builder.Options;
    }

    private sealed class DefaultSchemaContext(DbContextOptions<DefaultSchemaContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder builder) => builder.HasDefaultSchema("archive");
    }

    private sealed class SplitSchemaContext(DbContextOptions<SplitSchemaContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder builder)
            => builder.Entity<Product>().ToTable("Products")
                .SplitToTable("ProductData", "archive", t => t.Property(p => p.Price));
    }

    [Test]
    public void ModelRejectsDefaultAndSplitTableSchemas()
    {
        using var defaults = new DefaultSchemaContext(MigrationOptions<DefaultSchemaContext>());
        Assert.Throws<NotSupportedException>(() => _ = defaults.Model);
        using var split = new SplitSchemaContext(MigrationOptions<SplitSchemaContext>());
        Assert.Throws<NotSupportedException>(() => _ = split.Model);
    }

    private sealed class QualifiedContext(DbContextOptions<QualifiedContext> options) : DbContext(options);

    [DbContext(typeof(QualifiedContext))]
    [Migration("20260501000000_Qualified")]
    private sealed class QualifiedMigration : Migration
    {
        protected override void Up(MigrationBuilder builder)
        {
            builder.AddColumn<int>("Marker", "Products", nullable: true);
            builder.RenameColumn("Name", "Products", "ArchivedName", schema: "archive");
        }
    }

    [Test]
    public async Task QualifiedMigrationCannotChangeUnqualifiedTable()
    {
        Seed();
        await using var db = new QualifiedContext(MigrationOptions<QualifiedContext>());

        const string definition = "SELECT sql AS Value FROM sqlite_master WHERE type = 'table' AND name = 'Products'";
        var before = await _db.Database.SqlQueryRaw<string>(definition).SingleAsync();
        var migrator = db.GetService<IMigrator>();
        Assert.Throws<NotSupportedException>(() => migrator.GenerateScript());
        Assert.ThrowsAsync<NotSupportedException>(() => db.Database.MigrateAsync());
        Assert.That(await db.Database.GetAppliedMigrationsAsync(), Is.Empty);
        Assert.That(await _db.Products.OrderBy(p => p.Id).Select(p => p.Name).FirstAsync(), Is.EqualTo("ab1"));
        Assert.That(await db.Database.SqlQueryRaw<string>(definition).SingleAsync(), Is.EqualTo(before));
    }

    [Test]
    public void NamedHistorySchemaCannotFallBackToDefaultHistory()
    {
        var builder = new DbContextOptionsBuilder<Shop>(_options);
        var options = new ZoneTreeSqlDbContextOptionsBuilder(builder);
        Assert.Throws<NotSupportedException>(() => options.MigrationsHistoryTable("History", "archive"));
        options.MigrationsHistoryTable("History");
        using var db = new Shop(builder.Options);
        Assert.That(db.GetService<IHistoryRepository>().GetCreateScript(), Does.Contain("\"History\""));
    }

    [Test]
    public void SchemaChecksCoverTableIndexConstraintAndSeedOperations()
    {
        var builder = new MigrationBuilder(_db.Database.ProviderName);
        builder.EnsureSchema("archive");
        builder.DropSchema("archive");
        builder.RenameTable("Products", schema: "archive", newName: "Archived");
        builder.RenameTable("Products", newSchema: "archive");
        builder.DropTable("Products", schema: "archive");
        builder.RenameColumn("Name", "Products", "Label", schema: "archive");
        builder.AlterColumn<int>("Revision", "Products", schema: "archive");
        builder.RenameIndex("ByName", "ByLabel", "Products", schema: "archive");
        builder.DropIndex("ByName", "Products", schema: "archive");
        builder.AddForeignKey("FK", "Lines", "ProductId", "Products", principalSchema: "archive");
        builder.InsertData("Products", "Id", "INTEGER", 9, schema: "archive");
        builder.DeleteData("Products", "Id", "INTEGER", 9, schema: "archive");
        builder.UpdateData("Products", ["Id"], ["INTEGER"], [9], ["Name"], ["TEXT"], ["changed"], schema: "archive");

        var generator = _db.GetService<IMigrationsSqlGenerator>();
        foreach (var operation in builder.Operations)
            Assert.Throws<NotSupportedException>(() => generator.Generate([operation]), operation.GetType().Name);

        var table = new CreateTableOperation { Name = "Lines" };
        table.ForeignKeys.Add(new AddForeignKeyOperation { PrincipalTable = "Products", PrincipalSchema = "archive" });
        Assert.Throws<NotSupportedException>(() => generator.Generate([table]));
        table.ForeignKeys.Clear();
        table.Columns.Add(new AddColumnOperation { Schema = "archive", Name = "ProductId" });
        Assert.Throws<NotSupportedException>(() => generator.Generate([table]));
        table.Columns.Clear();
        table.PrimaryKey = new AddPrimaryKeyOperation { Schema = "archive" };
        Assert.Throws<NotSupportedException>(() => generator.Generate([table]));

        var literal = new DropIndexOperation { Name = "archive.ByName" };
        Assert.That(generator.Generate([literal]).Single().CommandText, Does.Contain("\"archive.ByName\""));
    }
}
