using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Scaffolding;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace ZoneTree.Sql.EFCore.Tests;

public sealed class MigrationContext(DbContextOptions<MigrationContext> options) : DbContext(options);

[DbContext(typeof(MigrationContext))]
[Migration("20260101000000_Create")]
public sealed class CreateMigration : Migration
{
    protected override void Up(MigrationBuilder builder)
    {
        builder.CreateTable("Ledger", c => new
        {
            Id = c.Column<int>(nullable: false),
            Value = c.Column<string>(nullable: true)
        }, constraints: t => t.PrimaryKey("PK_Ledger", x => x.Id));
    }

    protected override void Down(MigrationBuilder builder) => builder.DropTable("Ledger");
}

[DbContext(typeof(MigrationContext))]
[Migration("20260102000000_Change")]
public sealed class ChangeMigration : Migration
{
    protected override void Up(MigrationBuilder builder)
    {
        builder.RenameColumn("Value", "Ledger", "Description");
        builder.AddColumn<int>("Amount", "Ledger", nullable: false, defaultValue: 5);
        builder.CreateIndex("IX_Ledger_Amount", "Ledger", "Amount");
    }

    protected override void Down(MigrationBuilder builder)
    {
        builder.DropIndex("IX_Ledger_Amount", "Ledger");
        builder.DropColumn("Amount", "Ledger");
        builder.RenameColumn("Description", "Ledger", "Value");
    }
}

public sealed class Document
{
    public int Id { get; set; }
    public List<Details> History { get; set; } = [];
    public Details Info { get; set; } = new();
    public string? ExtraJson { get; set; }
    public TimeSpan Interval { get; set; }
    public DateTimeOffset Event { get; set; }
    public List<int> Scores { get; set; } = [];
    public string[] Tags { get; set; } = [];
    public ulong Big { get; set; }
}

public sealed class Details
{
    public int Number { get; set; }
    public string Label { get; set; } = "";
    public byte[] Bytes { get; set; } = [];
    [System.Text.Json.Serialization.JsonPropertyName("key.'[0]\"")]
    public string Escaped { get; set; } = "";
    public bool Flag { get; set; }
}

public sealed class DocumentContext(DbContextOptions<DocumentContext> options) : DbContext(options)
{
    public DbSet<Document> Documents => Set<Document>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.Entity<Document>().OwnsMany(x => x.History, owned => owned.ToJson());
        builder.Entity<Document>().OwnsOne(x => x.Info, owned => owned.ToJson());
        builder.Entity<Document>().Property(x => x.ExtraJson).HasColumnType("JSON");
    }
}

public partial class ProviderTests
{
    [Test]
    public void SequenceOperationsFailDuringSqlGeneration()
    {
        var builder = new MigrationBuilder(_db.Database.ProviderName);
        builder.CreateSequence("Serial");
        builder.AlterSequence("Serial", incrementBy: 2);
        builder.RestartSequence("Serial", 5);
        builder.RenameSequence("Serial", newName: "Other");
        builder.DropSequence("Other");

        var generator = _db.GetService<IMigrationsSqlGenerator>();
        foreach (var operation in builder.Operations)
        {
            var error = Assert.Throws<NotSupportedException>(() => generator.Generate([operation]));
            Assert.That(error!.Message, Is.EqualTo("ZoneTree.Sql does not support sequences."));
        }
    }

    [Test]
    public async Task MigrateUpAndDown()
    {
        var builder = new DbContextOptionsBuilder<MigrationContext>();
        if (server) builder.UseZoneTreeSqlServer(_connection);
        else builder.UseZoneTreeSql(_connection);
        await using var context = new MigrationContext(builder.Options);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync("20260101000000_Create");
        context.Database.ExecuteSqlRaw("INSERT INTO Ledger (Value) VALUES ('keep')");
        await context.Database.MigrateAsync();
        Assert.That(context.Database.GetAppliedMigrations().Count(), Is.EqualTo(2));
        Assert.That(context.Database.SqlQueryRaw<int>("SELECT Amount AS Value FROM Ledger").Single(), Is.EqualTo(5));
        migrator.Migrate("20260101000000_Create");
        Assert.That(context.Database.SqlQueryRaw<string>("SELECT Value FROM Ledger").Single(), Is.EqualTo("keep"));
        await migrator.MigrateAsync(Migration.InitialDatabase);
        Assert.That(await context.Database.GetAppliedMigrationsAsync(), Is.Empty);
    }

    [Test]
    public void ScaffoldKeysIndexesAndRelationships()
    {
        var services = new ServiceCollection();
        if (server) new ZoneTreeServerDesignServices().ConfigureDesignTimeServices(services);
        else new ZoneTreeDesignServices().ConfigureDesignTimeServices(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var factory = scope.ServiceProvider.GetRequiredService<IDatabaseModelFactory>();
        var model = factory.Create(_connection, new DatabaseModelFactoryOptions());
        var products = model.Tables.Single(t => t.Name == "Products");
        Assert.That(products.PrimaryKey!.Columns.Single().Name, Is.EqualTo("Id"));
        Assert.That(products.Indexes.Single(i => i.IsUnique).Columns.Single().Name, Is.EqualTo("Name"));
        Assert.That(model.Tables.Single(t => t.Name == "Lines").ForeignKeys.Single().PrincipalTable, Is.SameAs(products));
    }

    [Test]
    public async Task JsonAndConvertedTypes()
    {
        var builder = new DbContextOptionsBuilder<DocumentContext>();
        if (server) builder.UseZoneTreeSqlServer(_connection, o => o.UseNativeQueries(native));
        else builder.UseZoneTreeSql(_connection, o => o.UseNativeQueries(native));
        await using var context = new DocumentContext(builder.Options);
        await context.Database.ExecuteSqlRawAsync(context.Database.GenerateCreateScript());
        var doc = new Document
        {
            Interval = TimeSpan.FromTicks(-1234567), Big = ulong.MaxValue,
            Event = new DateTimeOffset(2025, 5, 1, 0, 0, 1, TimeSpan.FromHours(2)).AddTicks(123),
            Info = new Details { Number = 123, Label = "O'Brien", Flag = true },
            ExtraJson = """{"valid":true}"""
        };
        context.Add(doc);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        var copy = await context.Documents.SingleAsync(x => x.Info.Number > 100 && x.Info.Flag);
        Assert.That(copy.Info.Label, Is.EqualTo(doc.Info.Label));
        Assert.That(copy.Interval, Is.EqualTo(doc.Interval));
        Assert.That(copy.Big, Is.EqualTo(doc.Big));
        Assert.That(copy.Event.EqualsExact(doc.Event), Is.True);
        copy.Info.Number++;
        context.SaveChanges();
        copy.Info.Flag = false;
        context.SaveChanges();
        context.ChangeTracker.Clear();
        var changed = context.Documents.Single(x => x.Info.Number == 124);
        Assert.That(changed.Info.Flag, Is.False);
        Assert.That(changed.Info.Label, Is.EqualTo(doc.Info.Label));
    }
}

public sealed class Inventory
{
    public int Id { get; set; }
    public int Units { get; set; }
    public int Cost { get; set; }
    public int Total { get; set; }
}

public sealed class InventoryContext(DbContextOptions<InventoryContext> options) : DbContext(options)
{
    public DbSet<Inventory> Stock => Set<Inventory>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.Entity<Inventory>().Property(x => x.Total).HasComputedColumnSql("Units * Cost", stored: true);
        builder.Entity<Inventory>().HasIndex(x => x.Units).HasFilter("Units > 0");
    }
}

public partial class ProviderTests
{
    [Test]
    public async Task ComputedColumnAndFilteredIndex()
    {
        var options = new DbContextOptionsBuilder<InventoryContext>();
        if (server) options.UseZoneTreeSqlServer(_connection, o => o.UseNativeQueries(native));
        else options.UseZoneTreeSql(_connection, o => o.UseNativeQueries(native));
        await using var context = new InventoryContext(options.Options);
        var sql = context.Database.GenerateCreateScript();
        Assert.That(sql, Does.Contain("WHERE Units > 0"));
        await context.Database.ExecuteSqlRawAsync(sql);
        var item = new Inventory { Units = 4, Cost = 25 };
        context.Add(item);
        await context.SaveChangesAsync();
        Assert.That(item.Total, Is.EqualTo(100));
        item.Units++;
        context.SaveChanges();
        Assert.That(item.Total, Is.EqualTo(125));
    }
}
