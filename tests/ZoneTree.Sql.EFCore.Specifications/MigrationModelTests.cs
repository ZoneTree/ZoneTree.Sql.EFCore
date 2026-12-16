using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ZoneTree.Sql.EFCore.Specifications;

public sealed class MigrationModels : MigrationsTestBase<MigrationModels.Store>
{
    public MigrationModels(Store fixture) : base(fixture) => fixture.TestSqlLoggerFactory.Clear();

    protected override void AssertSql(params string[] expected)
    {
        if (expected.Length != 0)
        {
            base.AssertSql(expected);
            return;
        }

        // EF expects no DDL when both representations use text. ZoneTree
        // changes TEXT to validated JSON for these two ToJson conversions.
        Assert.Collection(Fixture.TestSqlLoggerFactory.SqlStatements,
            read => Assert.Contains("sqlite_master", read),
            create => Assert.Contains("\"Name\" JSON", create),
            copy => Assert.Contains("json_valid(\"Name\")", copy),
            drop => Assert.Equal("DROP TABLE \"Entity\";", drop),
            rename => Assert.Contains("RENAME TO \"Entity\"", rename));
    }

    protected override bool AssertComments => false;
    protected override string NonDefaultCollation => "NOCASE";

    public override Task Add_required_primitive_collection_with_custom_default_value_sql_to_existing_table()
        => Add_required_primitive_collection_with_custom_default_value_sql_to_existing_table_core("'[3, 2, 1]'");

    public override Task Add_required_primitve_collection_with_custom_default_value_sql_to_existing_table()
        => Add_required_primitve_collection_with_custom_default_value_sql_to_existing_table_core("'[3, 2, 1]'");

    private static async Task Unsupported(Func<Task> migrate, string message)
        => Assert.Equal(message, (await Assert.ThrowsAsync<NotSupportedException>(migrate)).Message);

    public override Task Alter_sequence_all_settings()
        => Unsupported(base.Alter_sequence_all_settings, "ZoneTree.Sql does not support sequences.");

    public override Task Alter_sequence_increment_by()
        => Unsupported(base.Alter_sequence_increment_by, "ZoneTree.Sql does not support sequences.");

    public override Task Alter_sequence_restart_with()
        => Unsupported(base.Alter_sequence_restart_with, "ZoneTree.Sql does not support sequences.");

    public override Task Alter_table_add_comment_non_default_schema()
        => Unsupported(base.Alter_table_add_comment_non_default_schema, "ZoneTree.Sql has no schemas.");

#if NET11_0_OR_GREATER
    public override Task Convert_owned_entity_with_no_schema_to_regular_entity()
        => Unsupported(base.Convert_owned_entity_with_no_schema_to_regular_entity, "ZoneTree.Sql has no schemas.");
#endif

    public override Task Create_schema()
        => Unsupported(base.Create_schema, "ZoneTree.Sql has no schemas.");

    public override Task Create_sequence()
        => Unsupported(base.Create_sequence, "ZoneTree.Sql does not support sequences.");

    public override Task Create_sequence_all_settings()
        => Unsupported(base.Create_sequence_all_settings, "ZoneTree.Sql has no schemas.");

    public override Task Create_sequence_long()
        => Unsupported(base.Create_sequence_long, "ZoneTree.Sql does not support sequences.");

    public override Task Create_sequence_short()
        => Unsupported(base.Create_sequence_short, "ZoneTree.Sql does not support sequences.");

    public override Task Create_table_all_settings()
        => Unsupported(base.Create_table_all_settings, "ZoneTree.Sql has no schemas.");

    public override Task Drop_sequence()
        => Unsupported(base.Drop_sequence, "ZoneTree.Sql does not support sequences.");

    public override Task Move_sequence()
        => Unsupported(base.Move_sequence, "ZoneTree.Sql does not support sequences.");

    public override Task Move_table()
        => Unsupported(base.Move_table, "ZoneTree.Sql has no schemas.");

    public override Task Rename_sequence()
        => Unsupported(base.Rename_sequence, "ZoneTree.Sql does not support sequences.");

    public sealed class Store : MigrationsFixtureBase
    {
        protected override bool ShouldLogCategory(string category)
            => category == DbLoggerCategory.Database.Command.Name;

        protected override string StoreName => nameof(MigrationModels);
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
        public override RelationalTestHelpers TestHelpers { get; } = new ZoneTreeTestHelpers();

        protected override IServiceCollection AddServices(IServiceCollection services)
        {
            services = base.AddServices(services);
            if (StoreFactory.Server) new ZoneTreeServerDesignServices().ConfigureDesignTimeServices(services);
            else new ZoneTreeDesignServices().ConfigureDesignTimeServices(services);
            return services;
        }
    }
}
