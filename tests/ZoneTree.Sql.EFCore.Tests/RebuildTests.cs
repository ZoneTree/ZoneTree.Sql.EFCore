using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NUnit.Framework;

namespace ZoneTree.Sql.EFCore.Tests;

public sealed class RebuildContext(DbContextOptions<RebuildContext> options) : DbContext(options);

[DbContext(typeof(RebuildContext))]
[Migration("20260301000000_Start")]
public sealed class StartRebuildMigration : Migration
{
    protected override void Up(MigrationBuilder builder)
    {
        builder.CreateTable("Entries", c => new
        {
            Id = c.Column<int>(nullable: false),
            Code = c.Column<string>(nullable: true)
        }, constraints: t => t.PrimaryKey("PK_Entries", x => x.Id));
        builder.CreateIndex("IX_Entries_Code", "Entries", "Code");
    }

    protected override void BuildTargetModel(ModelBuilder model)
    {
        model.Entity("Entry", e =>
        {
            e.ToTable("Entries");
            e.Property<int>("Id").HasColumnType("INTEGER");
            e.Property<string>("Code").HasColumnType("TEXT");
            e.HasKey("Id");
            e.HasIndex("Code");
        });
    }

    protected override void Down(MigrationBuilder builder) => builder.DropTable("Entries");
}

[DbContext(typeof(RebuildContext))]
[Migration("20260302000000_Rebuild")]
public sealed class RebuildMigration : Migration
{
    protected override void Up(MigrationBuilder builder)
    {
        builder.AlterColumn<string>("Code", "Entries", nullable: false, defaultValue: "was'null", oldNullable: true);
        builder.AddColumn<int>("Units", "Entries", nullable: false, defaultValue: 3);
        builder.AddCheckConstraint("CK_Entries", "Entries", "Units > 0");
        builder.AddUniqueConstraint("AK_Entries_Code", "Entries", "Code");
    }

    protected override void BuildTargetModel(ModelBuilder model)
    {
        model.Entity("Entry", e =>
        {
            e.ToTable("Entries", t => t.HasCheckConstraint("CK_Entries", "Units > 0"));
            e.Property<int>("Id").HasColumnType("INTEGER");
            e.Property<string>("Code").IsRequired().HasColumnType("TEXT");
            e.Property<int>("Units").HasColumnType("INTEGER");
            e.HasKey("Id");
            e.HasAlternateKey("Code");
            e.HasIndex("Code");
        });
    }

    protected override void Down(MigrationBuilder builder)
    {
        builder.DropCheckConstraint("CK_Entries", "Entries");
        builder.DropUniqueConstraint("AK_Entries_Code", "Entries");
        builder.DropColumn("Units", "Entries");
        builder.AlterColumn<string>("Code", "Entries", nullable: true);
    }
}

public partial class ProviderTests
{
    private RebuildContext RebuildDatabase()
    {
        var builder = new DbContextOptionsBuilder<RebuildContext>();
        if (server) builder.UseZoneTreeSqlServer(_connection);
        else builder.UseZoneTreeSql(_connection);
        var context = new RebuildContext(builder.Options);
        context.Database.Migrate("20260301000000_Start");
        return context;
    }

    [Test]
    public async Task RebuildPreservesDataDefaultsAndIndexes()
    {
        await using var context = RebuildDatabase();
        var db = context.Database;
        db.ExecuteSqlRaw("INSERT INTO Entries (Id, Code) VALUES (9, 'keep'), (12, NULL)");
        await db.MigrateAsync();
        Assert.That(db.SqlQueryRaw<string>("SELECT Code AS Value FROM Entries ORDER BY Id").ToArray(),
            Is.EqualTo(new[] { "keep", "was'null" }));
        Assert.That(db.SqlQueryRaw<int>("SELECT Units AS Value FROM Entries").ToArray(), Is.EqualTo(new[] { 3, 3 }));
        Assert.That(db.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sqlite_master WHERE name='IX_Entries_Code'").Single(), Is.EqualTo(1));
        Assert.Throws<ZoneTreeSqlException>(() => db.ExecuteSqlRaw("INSERT INTO Entries (Id, Code, Units) VALUES (15,'bad',-1)"));
        Assert.Throws<ZoneTreeSqlException>(() => db.ExecuteSqlRaw("INSERT INTO Entries (Id, Code, Units) VALUES (15,'keep',1)"));
        db.Migrate("20260301000000_Start");
        Assert.That(db.SqlQueryRaw<int>("SELECT Id AS Value FROM Entries ORDER BY Id").ToArray(), Is.EqualTo(new[] { 9, 12 }));
        db.ExecuteSqlRaw("INSERT INTO Entries (Id,Code) VALUES (15,NULL)");
    }

    [Test]
    public async Task RebuildRefusesUnexpectedCascadeAndRollsBackFailedCopy()
    {
        await using var context = RebuildDatabase();
        var db = context.Database;
        db.ExecuteSqlRaw("INSERT INTO Entries (Id, Code) VALUES (1,'a'),(2,'a')");
        db.ExecuteSqlRaw("CREATE TABLE Child (Id INTEGER PRIMARY KEY, Ref INTEGER REFERENCES Entries(Id) ON DELETE CASCADE)");
        db.ExecuteSqlRaw("INSERT INTO Child (Ref) VALUES (1)");
        Assert.ThrowsAsync<NotSupportedException>(() => db.MigrateAsync());
        Assert.That(db.SqlQueryRaw<int>("SELECT Ref AS Value FROM Child").Single(), Is.EqualTo(1));
        db.ExecuteSqlRaw("DROP TABLE Child");
        Assert.Throws<ZoneTreeSqlException>(() => db.Migrate());
        Assert.That(db.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM Entries").Single(), Is.EqualTo(2));
        Assert.That(db.GetAppliedMigrations().Count(), Is.EqualTo(1));
        db.ExecuteSqlRaw("DELETE FROM Entries WHERE Id = 2");
        await db.MigrateAsync();
        Assert.That(db.GetAppliedMigrations().Count(), Is.EqualTo(2));
    }

    [TestCase("CHECK (length(Code) > 1)")]
    [TestCase("UNIQUE")]
    [TestCase(", CONSTRAINT CK_Entries CHECK (Code <> 'forbidden')")]
    [TestCase(", CONSTRAINT AK_Entries_Code UNIQUE (Id, Code)")]
    public async Task RebuildRefusesUnmodeledConstraints(string rule)
    {
        await using var context = RebuildDatabase();
        var db = context.Database;
        db.ExecuteSqlRaw("DROP TABLE Entries");
        var ddl = "CREATE TABLE Entries (Id INTEGER PRIMARY KEY, Code TEXT " + rule + ")";
        db.ExecuteSqlRaw(ddl);
        db.ExecuteSqlRaw("INSERT INTO Entries VALUES (1, 'keep')");
        Assert.Throws<NotSupportedException>(() => db.Migrate());
        Assert.ThrowsAsync<NotSupportedException>(() => db.MigrateAsync());
        Assert.That(db.GetAppliedMigrations().Count(), Is.EqualTo(1));
        Assert.That(db.SqlQueryRaw<string>("SELECT Code AS Value FROM Entries").Single(), Is.EqualTo("keep"));
        Assert.That(db.SqlQueryRaw<string>("SELECT sql AS Value FROM sqlite_master WHERE name='Entries'").Single(),
            Does.Contain(rule.TrimStart(',', ' ')));
    }

    [Test]
    public void RebuildCannotBypassPreflightInScripts()
    {
        using var context = RebuildDatabase();
        var migrator = context.GetService<IMigrator>();
        Assert.That(migrator.GenerateScript(toMigration: "20260301000000_Start"), Does.Contain("Entries"));
        Assert.Throws<NotSupportedException>(() => migrator.GenerateScript());
    }
}
