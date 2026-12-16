using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.TestModels.Northwind;
using Xunit;
using ZoneTree.Sql.Client;

namespace ZoneTree.Sql.EFCore.Specifications;

// EF's default model omits columns that the Northwind raw SQL uses.
public sealed class SqlStore<TSuite> : NorthwindStore<TSuite>
{
    protected override Type ContextType => typeof(TSuite) == typeof(ScalarSql)
        ? typeof(UnmappedContext) : base.ContextType;

    protected override async Task SeedAsync(NorthwindContext context)
    {
        await base.SeedAsync(context);
        await context.Database.ExecuteSqlRawAsync("""
            ALTER TABLE Products ADD COLUMN UnitsOnOrder INTEGER;
            ALTER TABLE Products ADD COLUMN ReorderLevel INTEGER;
            """);
        foreach (var product in NorthwindData.Instance.Products)
            await context.Database.ExecuteSqlAsync($"""
                UPDATE Products SET UnitsOnOrder = {product.UnitsOnOrder}, ReorderLevel = {product.ReorderLevel}
                WHERE ProductID = {product.ProductID}
                """);
    }
}

public sealed class UnmappedContext(DbContextOptions options) : NorthwindRelationalContext(options)
{
    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        RestoreColumns<Order, UnmappedOrder>();
        RestoreColumns<Employee, UnmappedEmployee>();

        void RestoreColumns<TEntity, TResult>() where TEntity : class
        {
            var entity = builder.Entity<TEntity>();
            foreach (var property in typeof(TResult).GetProperties())
                if (entity.Metadata.FindProperty(property.Name) == null)
                    entity.Property(property.Name);
        }
    }
}

internal static class SqlParameters
{
    // Size is metadata in ZoneTree. Use distinct values with the same
    // parameter name and verify that both survive composition.
    internal static async Task AssertDistinctBindings(DbContext context, bool async)
    {
        IQueryable<UnmappedCustomer> ByCity(string city) => context.Database.SqlQueryRaw<UnmappedCustomer>(
            "SELECT * FROM Customers WHERE City = {0}", Create("city", city));
        var cities = ByCity("Seattle").Concat(ByCity("London")).Select(c => c.City).Distinct().OrderBy(c => c);
        Assert.Equal(new[] { "London", "Seattle" }, async ? await cities.ToArrayAsync() : cities.ToArray());
    }

    internal static DbParameter Create(string name, object value)
        => Environment.GetEnvironmentVariable("ZONETREE_SPEC_SERVER") == "1"
            ? new ZoneTreeSqlClientParameter { ParameterName = name, Value = value }
            : new ZoneTreeSqlParameter { ParameterName = name, Value = value };
}

public sealed class EntitySql(SqlStore<EntitySql> store) : FromSqlQueryTestBase<SqlStore<EntitySql>>(store)
{
    protected override DbParameter CreateDbParameter(string name, object value) => SqlParameters.Create(name, value);

    public override Task Bad_data_error_handling_invalid_cast(bool async) => IntegerAsPrice(async, false);
    public override Task Bad_data_error_handling_invalid_cast_projection(bool async) => IntegerAsPrice(async, true);

    // ZoneTree INTEGER is Int64, including a column mapped as Int32.
    private async Task IntegerAsPrice(bool async, bool project)
    {
        using var context = CreateContext();
        var products = context.Set<Product>().FromSqlRaw("""
            SELECT ProductID, SupplierID AS UnitPrice, ProductName, SupplierID, UnitsInStock, Discontinued
            FROM Products
            """);
        if (project)
        {
            var prices = products.Select(p => p.UnitPrice);
            var error = async ? await Assert.ThrowsAsync<InvalidOperationException>(() => prices.ToListAsync())
                : Assert.Throws<InvalidOperationException>(() => prices.ToList());
            Assert.Equal(RelationalStrings.ErrorMaterializingValueInvalidCast(typeof(decimal?), typeof(long)), error.Message);
        }
        else
        {
            var error = async ? await Assert.ThrowsAsync<InvalidOperationException>(() => products.ToListAsync())
                : Assert.Throws<InvalidOperationException>(() => products.ToList());
            Assert.Equal(CoreStrings.ErrorMaterializingPropertyInvalidCast(nameof(Product), nameof(Product.UnitPrice),
                typeof(decimal?), typeof(long)), error.Message);
        }
    }

    public override async Task Multiple_occurrences_of_FromSql_with_db_parameter_adds_two_parameters(bool async)
    {
        using var context = CreateContext();
        await SqlParameters.AssertDistinctBindings(context, async);
    }
}

public sealed class ScalarSql(SqlStore<ScalarSql> store) : SqlQueryTestBase<SqlStore<ScalarSql>>(store)
{
    protected override DbParameter CreateDbParameter(string name, object value) => SqlParameters.Create(name, value);

    public override async Task Multiple_occurrences_of_SqlQuery_with_db_parameter_adds_two_parameters(bool async)
    {
        using var context = CreateContext();
        await SqlParameters.AssertDistinctBindings(context, async);
    }
}
