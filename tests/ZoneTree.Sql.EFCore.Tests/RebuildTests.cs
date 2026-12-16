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
        if (server) builder.UseZoneTreeSqlServer(_connection, o => o.UseNativeQueries(native));
        else builder.UseZoneTreeSql(_connection, o => o.UseNativeQueries(native));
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
    public async Task RebuildRollsBackFailedCopyWithCascade()
    {
        await using var context = RebuildDatabase();
        var db = context.Database;
        db.ExecuteSqlRaw("INSERT INTO Entries (Id, Code) VALUES (1,'a'),(2,'a')");
        db.ExecuteSqlRaw("CREATE TABLE Child (Id INTEGER PRIMARY KEY, Ref INTEGER REFERENCES Entries(Id) ON DELETE CASCADE)");
        db.ExecuteSqlRaw("INSERT INTO Child (Ref) VALUES (1)");
        Assert.ThrowsAsync<ZoneTreeSqlException>(() => db.MigrateAsync());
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

    [TestCase("NO ACTION")]
    [TestCase("RESTRICT")]
    [TestCase("CASCADE")]
    [TestCase("SET NULL")]
    [TestCase("SET DEFAULT")]
    public async Task RebuildPreservesIncomingKeysAndDependencies(string action)
    {
        await using var context = RebuildDatabase();
        var db = context.Database;
        db.ExecuteSqlRaw("INSERT INTO Entries VALUES (4, 'four')");
        var sql = "CREATE TABLE Child (Id INTEGER PRIMARY KEY, Ref INTEGER REFERENCES Entries(Id) ON DELETE " +
                  action + ", Doubled INTEGER GENERATED ALWAYS AS (Ref * 2) STORED)";
        db.ExecuteSqlRaw(sql);
        db.ExecuteSqlRaw("""
            CREATE TABLE Leaf (Ref INTEGER REFERENCES Child(Id) ON DELETE CASCADE);
            CREATE TABLE Audit (Note TEXT);
            INSERT INTO Child (Id, Ref) VALUES (10, 4);
            INSERT INTO Leaf (rowid, Ref) VALUES (99, 10);
            CREATE VIEW Joined AS SELECT Code, Doubled FROM Entries JOIN Child ON Entries.Id = Child.Ref;
            CREATE INDEX IX_Extra ON Entries (lower(Code)) WHERE Code IS NOT NULL;
            CREATE INDEX IX_Child ON Child (Ref);
            CREATE TRIGGER LogEntry AFTER INSERT ON Entries BEGIN INSERT INTO Audit VALUES (NEW.Code); END;
            CREATE TRIGGER LogChild AFTER INSERT ON Child BEGIN INSERT INTO Audit VALUES ('child'); END;
            """);
        await db.MigrateAsync();
        Check();
        db.Migrate("20260301000000_Start");
        Check();
        db.ExecuteSqlRaw("INSERT INTO Entries VALUES (5, 'five')");
        db.ExecuteSqlRaw("INSERT INTO Child (Id, Ref) VALUES (11, 5)");
        Assert.That(db.SqlQueryRaw<string>("SELECT Note AS Value FROM Audit ORDER BY rowid").ToArray(),
            Is.EqualTo(new[] { "five", "child" }));
        Assert.Throws<ZoneTreeSqlException>(() => db.ExecuteSqlRaw("INSERT INTO Child (Id, Ref) VALUES (12, -1)"));

        void Check()
        {
            Assert.That(db.SqlQueryRaw<int>("SELECT Doubled AS Value FROM Joined WHERE Code='four'").Single(), Is.EqualTo(8));
            Assert.That(db.SqlQueryRaw<int>("SELECT rowid AS Value FROM Leaf WHERE Ref=10").Single(), Is.EqualTo(99));
            Assert.That(db.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM Audit").Single(), Is.Zero);
            Assert.That(db.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sqlite_master WHERE name IN ('IX_Extra','IX_Child')").Single(),
                Is.EqualTo(2));
        }
    }

    [Test]
    public async Task RebuildRollsBackWhenAViewWouldBreakAfterTheSwap()
    {
        await using var context = RebuildDatabase();
        var db = context.Database;
        db.Migrate();
        db.ExecuteSqlRaw("""
            INSERT INTO Entries VALUES (4, 'four', 3);
            CREATE VIEW Stock AS SELECT Units FROM Entries;
            CREATE TABLE Child (Ref INTEGER REFERENCES Entries(Id) ON DELETE CASCADE);
            INSERT INTO Child VALUES (4);
            """);
        Assert.ThrowsAsync<ZoneTreeSqlException>(() => db.MigrateAsync("20260301000000_Start"));
        Assert.That(db.SqlQueryRaw<int>("SELECT Units AS Value FROM Stock").Single(), Is.EqualTo(3));
        Assert.That(db.SqlQueryRaw<int>("SELECT Ref AS Value FROM Child").Single(), Is.EqualTo(4));
        Assert.That(db.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sqlite_master WHERE name LIKE '__ef_rebuild_%' OR name LIKE '__ef_backup_%'").Single(), Is.Zero);
        Assert.That(db.GetAppliedMigrations().Count(), Is.EqualTo(2));
        db.ExecuteSqlRaw("DROP VIEW Stock");
        await db.MigrateAsync("20260301000000_Start");
    }

    [Test]
    public void RebuildRefusesTriggerOnRemovedColumn()
    {
        using var context = RebuildDatabase();
        var db = context.Database;
        db.Migrate();
        db.ExecuteSqlRaw("""
            CREATE TABLE Audit (Value INTEGER);
            CREATE TRIGGER UnitsChange AFTER UPDATE OF Units ON Entries BEGIN
                INSERT INTO Audit VALUES (NEW.Units);
            END;
            """);
        Assert.Throws<NotSupportedException>(() => db.Migrate("20260301000000_Start"));
        db.ExecuteSqlRaw("INSERT INTO Entries VALUES (1, 'one', 5); UPDATE Entries SET Units = 6");
        Assert.That(db.SqlQueryRaw<int>("SELECT Value FROM Audit").Single(), Is.EqualTo(6));
        Assert.That(db.GetAppliedMigrations().Count(), Is.EqualTo(2));
    }

    [Test]
    public void RebuildRefusesCyclesWithDeleteActions()
    {
        using var context = RebuildDatabase();
        var db = context.Database;
        db.ExecuteSqlRaw("""
            CREATE TABLE A (Id INTEGER PRIMARY KEY, Ref INTEGER REFERENCES Entries(Id) ON DELETE CASCADE,
                BId INTEGER REFERENCES B(Id) ON DELETE SET NULL);
            CREATE TABLE B (Id INTEGER PRIMARY KEY, AId INTEGER REFERENCES A(Id) ON DELETE CASCADE);
            INSERT INTO Entries VALUES (1, 'a');
            INSERT INTO A VALUES (1, 1, NULL);
            INSERT INTO B VALUES (2, 1);
            UPDATE A SET BId = 2;
            """);
        Assert.Throws<NotSupportedException>(() => db.Migrate());
        Assert.That(db.SqlQueryRaw<int>("SELECT BId AS Value FROM A").Single(), Is.EqualTo(2));
        Assert.That(db.GetAppliedMigrations().Count(), Is.EqualTo(1));
    }

    [Test]
    public void RebuildScriptsUpgradeAndDowngrade()
    {
        using var context = RebuildDatabase();
        var db = context.Database;
        var migrator = context.GetService<IMigrator>();
        const string start = "20260301000000_Start", end = "20260302000000_Rebuild";
        db.ExecuteSqlRaw("INSERT INTO Entries VALUES (1, NULL)");
        db.ExecuteSqlRaw(migrator.GenerateScript(start, end));
        Assert.That(db.SqlQueryRaw<string>("SELECT Code AS Value FROM Entries").Single(), Is.EqualTo("was'null"));
        Assert.That(db.GetAppliedMigrations().Count(), Is.EqualTo(2));
        db.ExecuteSqlRaw(migrator.GenerateScript(end, start));
        Assert.That(db.GetAppliedMigrations().Count(), Is.EqualTo(1));
        db.ExecuteSqlRaw("INSERT INTO Entries VALUES (2, NULL)");
        db.Migrate(Migration.InitialDatabase);
        db.ExecuteSqlRaw(migrator.GenerateScript());
        Assert.That(db.GetAppliedMigrations().Count(), Is.EqualTo(2));
        Assert.Throws<NotSupportedException>(() => migrator.GenerateScript(options: MigrationsSqlGenerationOptions.NoTransactions));
        Assert.Throws<NotSupportedException>(() => migrator.GenerateScript(options: MigrationsSqlGenerationOptions.Idempotent));
    }

    [TestCase("CREATE TRIGGER Extra AFTER INSERT ON Entries BEGIN SELECT 1; END")]
    [TestCase("ALTER TABLE Entries ADD COLUMN Extra TEXT")]
    [TestCase("DROP INDEX IX_Entries_Code; CREATE INDEX IX_Entries_Code ON Entries(Id)")]
    [TestCase("CREATE TABLE More (Ref INTEGER REFERENCES entries(Id) ON DELETE CASCADE); INSERT INTO More VALUES (4)")]
    public void RebuildScriptRefusesSchemaDrift(string change)
    {
        using var context = RebuildDatabase();
        var db = context.Database;
        var sql = context.GetService<IMigrator>().GenerateScript("20260301000000_Start");
        db.ExecuteSqlRaw("INSERT INTO Entries VALUES (4, 'four')");
        db.ExecuteSqlRaw(change);
        Assert.Throws<ZoneTreeSqlException>(() => db.ExecuteSqlRaw(sql));
        Assert.That(db.SqlQueryRaw<int>("SELECT Id AS Value FROM Entries").Single(), Is.EqualTo(4));
        if (change.Contains("CASCADE"))
            Assert.That(db.SqlQueryRaw<int>("SELECT Ref AS Value FROM More").Single(), Is.EqualTo(4));
        Assert.That(db.GetAppliedMigrations().Count(), Is.EqualTo(1));
    }
}
