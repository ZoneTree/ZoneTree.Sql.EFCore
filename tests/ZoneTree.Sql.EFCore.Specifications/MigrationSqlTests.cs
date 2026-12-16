using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Xunit;

namespace ZoneTree.Sql.EFCore.Specifications;

public sealed class MigrationSql() : MigrationsSqlGeneratorTestBase(new ZoneTreeTestHelpers())
{
    private const string AddName = "ALTER TABLE \"Person\" ADD \"Name\" TEXT NULL;";
    private const string RequiresModel = "A table rebuild requires a target model and transactional migrations.";

    protected override string GetGeometryCollectionStoreType() => "geometry";

    protected override void Generate(Action<ModelBuilder>? buildAction, MigrationOperation[] operations,
        MigrationsSqlGenerationOptions options)
    {
        // EF's seed model and line-break examples assume a default dbo schema.
        // Use the unnamed schema for those tests, retaining explicit schema
        // references in the negative tests.
        if (operations is [CreateTableOperation { Schema: "dbo" } table])
        {
            table.Schema = null;
            foreach (var column in table.Columns) column.Schema = null;
        }

        if (buildAction != null && (operations is [UpdateDataOperation or DeleteDataOperation]
            || operations is [InsertDataOperation { Schema: null } insert] && insert.Columns.Length == insert.Values.GetLength(1)))
            base.Generate(builder =>
            {
                buildAction(builder);
                builder.HasDefaultSchema(null);
            }, operations, options);
        else
            base.Generate(buildAction, operations, options);
    }

    public override void AddColumnOperation_without_column_type()
    {
        base.AddColumnOperation_without_column_type();
        AssertSql("ALTER TABLE \"People\" ADD \"Alias\" TEXT NOT NULL;");
    }

    public override void AddColumnOperation_with_unicode_overridden()
    {
        base.AddColumnOperation_with_unicode_overridden();
        AssertSql(AddName);
    }

    public override void AddColumnOperation_with_unicode_no_model()
    {
        base.AddColumnOperation_with_unicode_no_model();
        AssertSql(AddName);
    }

    public override void AddColumnOperation_with_fixed_length_no_model()
    {
        base.AddColumnOperation_with_fixed_length_no_model();
        AssertSql(AddName);
    }

    public override void AddColumnOperation_with_maxLength_overridden()
    {
        base.AddColumnOperation_with_maxLength_overridden();
        AssertSql(AddName);
    }

    public override void AddColumnOperation_with_maxLength_no_model()
    {
        base.AddColumnOperation_with_maxLength_no_model();
        AssertSql(AddName);
    }

    public override void AddColumnOperation_with_precision_and_scale_overridden()
    {
        base.AddColumnOperation_with_precision_and_scale_overridden();
        AssertSql("ALTER TABLE \"Person\" ADD \"Pi\" DECIMAL(15,10) NOT NULL;");
    }

    public override void AddColumnOperation_with_precision_and_scale_no_model()
    {
        base.AddColumnOperation_with_precision_and_scale_no_model();
        AssertSql("ALTER TABLE \"Person\" ADD \"Pi\" DECIMAL(20,7) NOT NULL;");
    }

    public override void AddForeignKeyOperation_without_principal_columns()
        => Assert.Equal(RequiresModel,
            Assert.Throws<NotSupportedException>(() => base.AddForeignKeyOperation_without_principal_columns()).Message);

    public override void AlterColumnOperation_without_column_type()
        => Assert.Equal(RequiresModel,
            Assert.Throws<NotSupportedException>(() => base.AlterColumnOperation_without_column_type()).Message);

    public override void RenameTableOperation_legacy()
        => Assert.Equal("ZoneTree.Sql has no schemas.",
            Assert.Throws<NotSupportedException>(() => base.RenameTableOperation_legacy()).Message);

    public override void RenameTableOperation()
        => Assert.Equal("ZoneTree.Sql has no schemas.",
            Assert.Throws<NotSupportedException>(() => base.RenameTableOperation()).Message);

    public override void SqlOperation()
    {
        base.SqlOperation();
        AssertSql("-- I <3 DDL");
    }

    public override void InsertDataOperation_all_args_spatial()
        => Assert.Equal(RelationalStrings.UnsupportedDataOperationStoreType("geometry", "dbo.People.Geometry"),
            Assert.Throws<InvalidOperationException>(() => base.InsertDataOperation_all_args_spatial()).Message);

    public override void InsertDataOperation_required_args()
    {
        base.InsertDataOperation_required_args();
        AssertSql("""
            INSERT INTO "People" ("First Name")
            VALUES ('John');
            """);
    }

    public override void InsertDataOperation_required_args_composite()
    {
        base.InsertDataOperation_required_args_composite();
        AssertSql("""
            INSERT INTO "People" ("First Name", "Last Name")
            VALUES ('John', 'Snow');
            """);
    }

    public override void InsertDataOperation_required_args_multiple_rows()
    {
        base.InsertDataOperation_required_args_multiple_rows();
        AssertSql("""
            INSERT INTO "People" ("First Name")
            VALUES ('John');
            INSERT INTO "People" ("First Name")
            VALUES ('Daenerys');
            """);
    }

    public override void InsertDataOperation_throws_for_unsupported_column_types()
        => base.InsertDataOperation_throws_for_unsupported_column_types();

    public override void DeleteDataOperation_all_args()
    {
        base.DeleteDataOperation_all_args();
        AssertSql("""
            DELETE FROM "People"
            WHERE "First Name" = 'Hodor'
            RETURNING 1;
            DELETE FROM "People"
            WHERE "First Name" = 'Daenerys'
            RETURNING 1;
            DELETE FROM "People"
            WHERE "First Name" = 'John'
            RETURNING 1;
            DELETE FROM "People"
            WHERE "First Name" = 'Arya'
            RETURNING 1;
            DELETE FROM "People"
            WHERE "First Name" = 'Harry'
            RETURNING 1;
            """);
    }

    public override void DeleteDataOperation_all_args_composite()
    {
        base.DeleteDataOperation_all_args_composite();
        AssertSql("""
            DELETE FROM "People"
            WHERE "First Name" = 'Hodor' AND "Last Name" IS NULL
            RETURNING 1;
            DELETE FROM "People"
            WHERE "First Name" = 'Daenerys' AND "Last Name" = 'Targaryen'
            RETURNING 1;
            DELETE FROM "People"
            WHERE "First Name" = 'John' AND "Last Name" = 'Snow'
            RETURNING 1;
            DELETE FROM "People"
            WHERE "First Name" = 'Arya' AND "Last Name" = 'Stark'
            RETURNING 1;
            DELETE FROM "People"
            WHERE "First Name" = 'Harry' AND "Last Name" = 'Strickland'
            RETURNING 1;
            """);
    }

    public override void DeleteDataOperation_required_args()
    {
        base.DeleteDataOperation_required_args();
        AssertSql("""
            DELETE FROM "People"
            WHERE "Last Name" = 'Snow'
            RETURNING 1;
            """);
    }

    public override void DeleteDataOperation_required_args_composite()
    {
        base.DeleteDataOperation_required_args_composite();
        AssertSql("""
            DELETE FROM "People"
            WHERE "First Name" = 'John' AND "Last Name" = 'Snow'
            RETURNING 1;
            """);
    }

    public override void UpdateDataOperation_all_args()
    {
        base.UpdateDataOperation_all_args();
        AssertSql("""
            UPDATE "People" SET "Birthplace" = 'Winterfell', "House Allegiance" = 'Stark', "Culture" = 'Northmen'
            WHERE "First Name" = 'Hodor'
            RETURNING 1;
            UPDATE "People" SET "Birthplace" = 'Dragonstone', "House Allegiance" = 'Targaryen', "Culture" = 'Valyrian'
            WHERE "First Name" = 'Daenerys'
            RETURNING 1;
            """);
    }

    public override void UpdateDataOperation_all_args_composite()
    {
        base.UpdateDataOperation_all_args_composite();
        AssertSql("""
            UPDATE "People" SET "House Allegiance" = 'Stark'
            WHERE "First Name" = 'Hodor' AND "Last Name" IS NULL
            RETURNING 1;
            UPDATE "People" SET "House Allegiance" = 'Targaryen'
            WHERE "First Name" = 'Daenerys' AND "Last Name" = 'Targaryen'
            RETURNING 1;
            """);
    }

    public override void UpdateDataOperation_all_args_composite_multi()
    {
        base.UpdateDataOperation_all_args_composite_multi();
        AssertSql("""
            UPDATE "People" SET "Birthplace" = 'Winterfell', "House Allegiance" = 'Stark', "Culture" = 'Northmen'
            WHERE "First Name" = 'Hodor' AND "Last Name" IS NULL
            RETURNING 1;
            UPDATE "People" SET "Birthplace" = 'Dragonstone', "House Allegiance" = 'Targaryen', "Culture" = 'Valyrian'
            WHERE "First Name" = 'Daenerys' AND "Last Name" = 'Targaryen'
            RETURNING 1;
            """);
    }

    public override void UpdateDataOperation_all_args_multi()
    {
        base.UpdateDataOperation_all_args_multi();
        AssertSql("""
            UPDATE "People" SET "Birthplace" = 'Dragonstone', "House Allegiance" = 'Targaryen', "Culture" = 'Valyrian'
            WHERE "First Name" = 'Daenerys'
            RETURNING 1;
            """);
    }

    public override void UpdateDataOperation_required_args()
    {
        base.UpdateDataOperation_required_args();
        AssertSql("""
            UPDATE "People" SET "House Allegiance" = 'Targaryen'
            WHERE "First Name" = 'Daenerys'
            RETURNING 1;
            """);
    }

    public override void UpdateDataOperation_required_args_multiple_rows()
    {
        base.UpdateDataOperation_required_args_multiple_rows();
        AssertSql("""
            UPDATE "People" SET "House Allegiance" = 'Stark'
            WHERE "First Name" = 'Hodor'
            RETURNING 1;
            UPDATE "People" SET "House Allegiance" = 'Targaryen'
            WHERE "First Name" = 'Daenerys'
            RETURNING 1;
            """);
    }

    public override void UpdateDataOperation_required_args_composite()
    {
        base.UpdateDataOperation_required_args_composite();
        AssertSql("""
            UPDATE "People" SET "House Allegiance" = 'Targaryen'
            WHERE "First Name" = 'Daenerys' AND "Last Name" = 'Targaryen'
            RETURNING 1;
            """);
    }

    public override void UpdateDataOperation_required_args_composite_multi()
    {
        base.UpdateDataOperation_required_args_composite_multi();
        AssertSql("""
            UPDATE "People" SET "Birthplace" = 'Dragonstone', "House Allegiance" = 'Targaryen', "Culture" = 'Valyrian'
            WHERE "First Name" = 'Daenerys' AND "Last Name" = 'Targaryen'
            RETURNING 1;
            """);
    }

    public override void UpdateDataOperation_required_args_multi()
    {
        base.UpdateDataOperation_required_args_multi();
        AssertSql("""
            UPDATE "People" SET "Birthplace" = 'Dragonstone', "House Allegiance" = 'Targaryen', "Culture" = 'Valyrian'
            WHERE "First Name" = 'Daenerys'
            RETURNING 1;
            """);
    }

    public override void DefaultValue_with_line_breaks(bool isUnicode)
    {
        base.DefaultValue_with_line_breaks(isUnicode);
        AssertDefault("\r\nVarious Line\rBreaks\n");
    }

    public override void DefaultValue_with_line_breaks_2(bool isUnicode)
    {
        base.DefaultValue_with_line_breaks_2(isUnicode);
        AssertDefault(string.Concat(Enumerable.Range(0, 300).Select(i => $"{i}\r\n")));
    }

    public override void Sequence_restart_operation(long? startsAt)
        => Assert.Equal("ZoneTree.Sql does not support sequences.",
            Assert.Throws<NotSupportedException>(() => base.Sequence_restart_operation(startsAt)).Message);

    private void AssertDefault(string value)
        => AssertSql($"""
            CREATE TABLE "TestLineBreaks" (
                "TestDefaultValue" TEXT NOT NULL DEFAULT '{value}'
            );
            """);
}
