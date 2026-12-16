using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NUnit.Framework;

namespace ZoneTree.Sql.EFCore.Tests;

public sealed class NodeContext(DbContextOptions<NodeContext> options) : DbContext(options);

[DbContext(typeof(NodeContext))]
[Migration("20260401000000_Tree")]
public sealed class TreeMigration : Migration
{
    protected override void Up(MigrationBuilder builder)
    {
        builder.CreateTable("Nodes", c => new
        {
            Id = c.Column<int>(nullable: false),
            ParentId = c.Column<int>(nullable: true),
            Caption = c.Column<string>(nullable: true)
        }, constraints: t =>
        {
            t.PrimaryKey("PK_Nodes", x => x.Id);
            t.ForeignKey("FK_Parent", x => x.ParentId, "Nodes", "Id", onDelete: ReferentialAction.Cascade);
        });
        builder.CreateTable("Links", c => new
        {
            Id = c.Column<int>(nullable: false),
            NodeId = c.Column<int>(nullable: false)
        }, constraints: t =>
        {
            t.PrimaryKey("PK_Links", x => x.Id);
            t.ForeignKey("FK_Node", x => x.NodeId, "Nodes", "Id", onDelete: ReferentialAction.Cascade);
        });
        builder.Sql("""
            CREATE TABLE Events (Message TEXT);
            CREATE TABLE Watchers (NodeId INTEGER REFERENCES Nodes(Id) ON DELETE NO ACTION);
            CREATE TABLE Readers (NodeId INTEGER REFERENCES Nodes(Id) ON DELETE RESTRICT);
            CREATE VIEW Names AS SELECT Caption AS Name FROM Nodes;
            CREATE INDEX CustomName ON Nodes (Caption) WHERE Caption IS NOT NULL;
            CREATE TRIGGER NewNode AFTER INSERT ON Nodes BEGIN
                INSERT INTO Events VALUES (NEW.Caption);
                INSERT INTO Events VALUES ('inserted');
            END;
            """);
    }

    protected override void BuildTargetModel(ModelBuilder model) => Configure(model, "Caption", false);

    internal static void Configure(ModelBuilder model, string name, bool required)
    {
        model.Entity("Node", e =>
        {
            e.ToTable("Nodes", t => t.HasTrigger("NewNode"));
            e.Property<int>("Id").HasColumnType("INTEGER");
            e.Property<int?>("ParentId").HasColumnType("INTEGER");
            e.Property<string>(name).HasColumnType("TEXT").IsRequired(required);
            e.HasKey("Id");
            e.HasOne("Node").WithMany().HasForeignKey("ParentId").HasConstraintName("FK_Parent").OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity("Link", e =>
        {
            e.ToTable("Links");
            e.Property<int>("Id").HasColumnType("INTEGER");
            e.Property<int>("NodeId").HasColumnType("INTEGER");
            e.HasKey("Id");
            e.HasOne("Node").WithMany().HasForeignKey("NodeId").HasConstraintName("FK_Node").OnDelete(DeleteBehavior.Cascade);
        });
    }
}

[DbContext(typeof(NodeContext))]
[Migration("20260402000000_RenameNode")]
public sealed class RenameNodeMigration : Migration
{
    protected override void Up(MigrationBuilder builder)
    {
        builder.RenameColumn("Caption", "Nodes", "Label");
        builder.AlterColumn<string>("Label", "Nodes", nullable: false, defaultValue: "unnamed", oldNullable: true);
    }

    protected override void BuildTargetModel(ModelBuilder model) => TreeMigration.Configure(model, "Label", true);

    protected override void Down(MigrationBuilder builder)
    {
        builder.RenameColumn("Label", "Nodes", "Caption");
        builder.AlterColumn<string>("Caption", "Nodes", nullable: true);
    }
}

public partial class ProviderTests
{
    private sealed class DowngradeConflict : DbCommandInterceptor
    {
        public int Attempts { get; private set; }

        public override int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result)
        {
            // The schema changes and the history delete have both run. EF
            // must roll them back together before replaying the downgrade.
            if (command.CommandText.StartsWith("DELETE FROM \"__EFMigrationsHistory\"", StringComparison.Ordinal)
                && ++Attempts == 1)
                throw new ZoneTreeSqlException(ZoneTreeSqlErrorCode.Busy, "downgrade conflict");
            return result;
        }
    }

    [TestCase(true, false)]
    [TestCase(false, false)]
    [TestCase(false, true)]
    public async Task RebuildWithRenamePreservesSelfReferencesAndModeledDependents(bool script, bool injectConflict)
    {
        const string start = "20260401000000_Tree", end = "20260402000000_RenameNode";
        var builder = new DbContextOptionsBuilder<NodeContext>();
        if (server) builder.UseZoneTreeSqlServer(_connection, o => o.UseNativeQueries(native));
        else builder.UseZoneTreeSql(_connection, o => o.UseNativeQueries(native));
        // Back-to-back rebuilds can race background cleanup of dropped storage.
        // Opt into replay for the transaction owned by the migrator.
        if (!script) new ZoneTreeSqlDbContextOptionsBuilder(builder).EnableConflictRetries();
        var conflict = new DowngradeConflict();
        if (injectConflict) builder.AddInterceptors(conflict);
        await using var context = new NodeContext(builder.Options);
        var db = context.Database;
        var migrator = context.GetService<IMigrator>();
        await db.MigrateAsync(start);
        db.ExecuteSqlRaw("""
            INSERT INTO Nodes VALUES (8, NULL, 'parent');
            INSERT INTO Nodes VALUES (1, 8, NULL);
            INSERT INTO Links VALUES (1, 1);
            INSERT INTO Watchers VALUES (1);
            INSERT INTO Readers VALUES (1);
            DELETE FROM Events;
            """);
        if (script) db.ExecuteSqlRaw(migrator.GenerateScript(start, end));
        else await db.MigrateAsync();

        Assert.That(db.SqlQueryRaw<string>("SELECT Name AS Value FROM Names ORDER BY Name").ToArray(),
            Is.EqualTo(new[] { "parent", "unnamed" }));
        Assert.That(db.SqlQueryRaw<int>("SELECT NodeId AS Value FROM Links").Single(), Is.EqualTo(1));
        Assert.That(db.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM Events").Single(), Is.Zero);
        db.ExecuteSqlRaw("INSERT INTO Nodes (Id, Label) VALUES (9, 'renamed')");
        Assert.That(db.SqlQueryRaw<string>("SELECT Message AS Value FROM Events ORDER BY rowid").ToArray(),
            Is.EqualTo(new[] { "renamed", "inserted" }));
        if (script) db.ExecuteSqlRaw(migrator.GenerateScript(end, start));
        else db.Migrate(start);

        if (injectConflict) Assert.That(conflict.Attempts, Is.GreaterThanOrEqualTo(2));
        Assert.That(db.GetAppliedMigrations(), Is.EqualTo(new[] { start }));

        Assert.That(db.SqlQueryRaw<string>("SELECT Caption AS Value FROM Nodes WHERE Id=9").Single(), Is.EqualTo("renamed"));
        Assert.That(db.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sqlite_master WHERE name='CustomName'").Single(), Is.EqualTo(1));
        Assert.That(db.SqlQueryRaw<int>("SELECT NodeId AS Value FROM Watchers").Single(), Is.EqualTo(1));
        Assert.That(db.SqlQueryRaw<int>("SELECT NodeId AS Value FROM Readers").Single(), Is.EqualTo(1));
        db.ExecuteSqlRaw("DELETE FROM Watchers; DELETE FROM Readers; DELETE FROM Nodes WHERE Id=8");
        Assert.That(db.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM Links").Single(), Is.Zero);
        Assert.That(db.SqlQueryRaw<int>("SELECT Id AS Value FROM Nodes").Single(), Is.EqualTo(9));
    }
}
