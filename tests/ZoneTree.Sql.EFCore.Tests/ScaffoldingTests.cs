using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Scaffolding;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace ZoneTree.Sql.EFCore.Tests;

public partial class ProviderTests
{
    [Test]
    public void ScaffoldCompileAndRecreateSchema()
    {
        _db.Database.ExecuteSqlRaw("""
            CREATE TABLE Stock (
                Id INTEGER CONSTRAINT CustomPK PRIMARY KEY,
                Code TEXT NOT NULL CHECK (length(Code) > 1),
                Units INTEGER NOT NULL,
                CONSTRAINT CK_Stock_1 CHECK (Units >= 0),
                CONSTRAINT "Code rule" CHECK (Code <> 'can''t; sell'));
            CREATE TABLE Notes (Id INTEGER PRIMARY KEY, Message TEXT,
                StockRef INTEGER CONSTRAINT CustomFK REFERENCES Stock(Id) ON DELETE CASCADE);
            CREATE UNIQUE INDEX "Code lookup" ON Stock(lower(Code), Units DESC) WHERE Units > 0;
            CREATE INDEX IX_Units ON Stock(Units DESC) WHERE Units > 1;
            CREATE VIEW Z_StockNames AS SELECT Id, Code FROM Stock;
            CREATE VIEW A_Listing AS SELECT Code FROM Z_StockNames;
            DROP VIEW Z_StockNames;
            CREATE VIEW Z_StockNames AS SELECT Id, Code FROM Stock;
            CREATE TRIGGER RecordStock AFTER INSERT ON Stock BEGIN
                INSERT INTO Notes(Message) VALUES (NEW.Code);
                INSERT INTO Notes(Message) VALUES ('added; stock');
            END;
            CREATE TRIGGER RemoveStock INSTEAD OF DELETE ON Z_StockNames BEGIN
                DELETE FROM Stock WHERE Id=OLD.Id;
            END;
            """);

        var services = new ServiceCollection();
        if (server) new ZoneTreeServerDesignServices().ConfigureDesignTimeServices(services);
        else new ZoneTreeDesignServices().ConfigureDesignTimeServices(services);
        services.AddEntityFrameworkDesignTimeServices();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var scaffolder = scope.ServiceProvider.GetRequiredService<IReverseEngineerScaffolder>();
        var files = scaffolder.ScaffoldModel(_connection,
            new DatabaseModelFactoryOptions(["Stock", "Notes", "Z_StockNames", "A_Listing"]), new(),
            new ModelCodeGenerationOptions
            {
                ContextName = "GeneratedContext", ModelNamespace = "Recreated", Language = "C#",
                SuppressOnConfiguring = true, UseNullableReferenceTypes = true, UseDataAnnotations = !native
            });
        var code = files.ContextFile.Code;
        Assert.That(code, Does.Contain("HasCheckConstraint").And.Not.Contain("ZoneTree:Check:"));
        Assert.That(code, Does.Not.Contain("Products").And.Not.Contain(_connection));
        using var context = CompileContext(files);
        var model = context.GetService<IDesignTimeModel>().Model.GetRelationalModel();
        var stock = model.FindTable("Stock", null)!;
        Assert.That(stock.PrimaryKey!.Name, Is.EqualTo("CustomPK"));
        Assert.That(stock.ReferencingForeignKeyConstraints.Single().Name, Is.EqualTo("CustomFK"));
        Assert.That(stock.CheckConstraints.Select(c => c.Name),
            Is.EquivalentTo(new[] { "CK_Stock_1", "CK_Stock_2", "Code rule" }));
        Assert.That(stock.Indexes.Select(i => i.Name), Is.EquivalentTo(new[] { "IX_Units" }));
        Assert.That(model.Tables.Select(t => t.Name), Is.EquivalentTo(new[] { "Stock", "Notes" }));
        var differ = context.GetService<IMigrationsModelDiffer>();
        Assert.That(differ.HasDifferences(model, model), Is.False);
        Assert.That(differ.GetDifferences(model, model), Is.Empty);
        var generator = context.GetService<IMigrationsSqlGenerator>();
        var db = context.Database;
        // A rebuild against the original database must recognize anonymous
        // checks from the generated model without dropping custom objects.
        db.ExecuteSqlRaw("INSERT INTO Stock VALUES (10, 'first', 1)");
        using (var transaction = db.BeginTransaction())
        {
            var commands = generator.Generate(
                [new AlterColumnOperation { Table = "Stock", Name = "Units", ClrType = typeof(long) }], model.Model);
            foreach (var command in commands) command.ExecuteNonQuery(context.GetService<IRelationalConnection>());
            transaction.Commit();
        }
        Assert.That(db.SqlQueryRaw<string>("SELECT Code AS Value FROM A_Listing").Single(), Is.EqualTo("first"));
        Assert.That(db.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM Notes").Single(), Is.EqualTo(2));
        Assert.Throws<ZoneTreeSqlException>(() => db.ExecuteSqlRaw("INSERT INTO Stock VALUES (11, 'FIRST', 1)"));

        foreach (var command in generator.Generate(differ.GetDifferences(model, null)))
            db.ExecuteSqlRaw(command.CommandText);
        db.ExecuteSqlRaw(db.GenerateCreateScript());

        db.ExecuteSqlRaw("INSERT INTO Stock VALUES (1, 'Apples', 3)");
        Assert.That(db.SqlQueryRaw<string>("SELECT Code AS Value FROM A_Listing").Single(), Is.EqualTo("Apples"));
        Assert.That(db.SqlQueryRaw<string>("SELECT Message AS Value FROM Notes ORDER BY Id").ToArray(),
            Is.EqualTo(new[] { "Apples", "added; stock" }));
        Assert.Throws<ZoneTreeSqlException>(() => db.ExecuteSqlRaw("INSERT INTO Stock VALUES (2, 'APPLES', 3)"));
        Assert.Throws<ZoneTreeSqlException>(() => db.ExecuteSqlRaw("INSERT INTO Stock VALUES (2, 'x', 1)"));
        Assert.Throws<ZoneTreeSqlException>(() => db.ExecuteSqlRaw("INSERT INTO Stock VALUES (2, 'xx', -1)"));
        Assert.Throws<ZoneTreeSqlException>(() => db.ExecuteSqlRaw("INSERT INTO Stock VALUES (2, 'can''t; sell', 1)"));
        db.ExecuteSqlRaw("INSERT INTO Stock VALUES (2, 'APPLES', 0); DELETE FROM Z_StockNames WHERE Id=1");
        Assert.That(db.SqlQueryRaw<int>("SELECT Id AS Value FROM Stock").Single(), Is.EqualTo(2));

        // Changing only stored SQL must produce a reversible migration.
        files.ContextFile.Code = code.Replace("added; stock", "changed; stock")
            .Replace("lower(Code)", "upper(Code)").Replace("SELECT Id, Code FROM Stock", "SELECT Id, Code FROM Stock WHERE Units > 0");
        using var updated = CompileContext(files);
        var revised = updated.GetService<IDesignTimeModel>().Model.GetRelationalModel();
        Assert.That(differ.HasDifferences(model, revised), Is.True);
        Apply(model, revised);
        db.ExecuteSqlRaw("INSERT INTO Stock VALUES (3, 'Pears', 2)");
        Assert.That(db.SqlQueryRaw<string>("SELECT Code AS Value FROM A_Listing").Single(), Is.EqualTo("Pears"));
        Assert.That(db.SqlQueryRaw<string>("SELECT Message AS Value FROM Notes ORDER BY Id DESC LIMIT 1").Single(),
            Is.EqualTo("changed; stock"));
        Assert.That(db.SqlQueryRaw<string>("SELECT sql AS Value FROM sqlite_master WHERE name='Code lookup'").Single(),
            Does.Contain("upper(Code)"));
        db.ExecuteSqlRaw("DELETE FROM Z_StockNames WHERE Id=3");
        Apply(revised, model);
        Assert.That(db.SqlQueryRaw<string>("SELECT Code AS Value FROM A_Listing").Single(), Is.EqualTo("APPLES"));

        void Apply(IRelationalModel source, IRelationalModel target)
        {
            var operations = differ.GetDifferences(source, target);
            Assert.That(operations, Is.All.TypeOf<SqlOperation>());
            foreach (var command in generator.Generate(operations, target.Model)) db.ExecuteSqlRaw(command.CommandText);
        }
    }

    [TestCase("ZoneTree:IndexSql:IX_Other", "CREATE INDEX IX_Other ON Other(lower(Code))")]
    [TestCase("ZoneTree:TriggersSql", "CREATE TRIGGER Extra AFTER INSERT ON Stock BEGIN SELECT 1; END; DROP TABLE Stock;")]
    public void ScaffoldRejectsMismatchedOrExtraStatements(string name, string sql)
    {
        var model = new ModelBuilder();
        var entity = model.Entity("Item").ToTable("Stock");
        entity.Property<long>("Id").HasColumnType("INTEGER");
        entity.HasKey("Id");
        entity.HasAnnotation(name, sql);
        var target = _db.GetService<IModelRuntimeInitializer>().Initialize(model.FinalizeModel(), designTime: true);
        var differ = _db.GetService<IMigrationsModelDiffer>();
        Assert.Throws<InvalidOperationException>(() => differ.GetDifferences(null, target.GetRelationalModel()));
    }

    private DbContext CompileContext(ScaffoldedModel files)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Where(p => Path.GetFileName(p) is "System.Private.CoreLib.dll" or "System.Runtime.dll" or "System.Collections.dll"
                or "System.ComponentModel.Annotations.dll" or "System.Linq.Expressions.dll" or "Microsoft.EntityFrameworkCore.dll"
                or "Microsoft.EntityFrameworkCore.Abstractions.dll" or "Microsoft.EntityFrameworkCore.Relational.dll")
            .Select(p => MetadataReference.CreateFromFile(p));
        var compilation = CSharpCompilation.Create("Recreated" + Guid.NewGuid().ToString("N"),
            files.AdditionalFiles.Append(files.ContextFile).Select(f => CSharpSyntaxTree.ParseText(f.Code, path: f.Path)),
            references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        Assert.That(result.Success, Is.True, string.Join("\n", result.Diagnostics) + "\n" + files.ContextFile.Code);
        var type = Assembly.Load(stream.ToArray()).GetType("Recreated.GeneratedContext", true)!;
        var builder = (DbContextOptionsBuilder)Activator.CreateInstance(typeof(DbContextOptionsBuilder<>).MakeGenericType(type))!;
        if (server) builder.UseZoneTreeSqlServer(_connection, o => o.UseNativeQueries(native));
        else builder.UseZoneTreeSql(_connection, o => o.UseNativeQueries(native));
        return (DbContext)Activator.CreateInstance(type, builder.Options)!;
    }
}
