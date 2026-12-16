using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.TestModels.Northwind;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Xunit;
using static ZoneTree.Sql.EFCore.Specifications.QueryAssertions;

namespace ZoneTree.Sql.EFCore.Specifications;

public sealed class NorthwindFunctions(NorthwindStore<NorthwindFunctions> store)
    : NorthwindFunctionsQueryRelationalTestBase<NorthwindStore<NorthwindFunctions>>(store);

public sealed class NorthwindMiscellaneous(NorthwindStore<NorthwindMiscellaneous> store)
    : NorthwindMiscellaneousQueryRelationalTestBase<NorthwindStore<NorthwindMiscellaneous>>(store)
{
    public override Task Client_code_unknown_method(bool async)
        => AssertTranslationFailedWithDetails(() => base.Client_code_unknown_method(async),
            CoreStrings.QueryUnableToTranslateMethod(
                "Microsoft.EntityFrameworkCore.Query.NorthwindMiscellaneousQueryTestBase<" +
                "ZoneTree.Sql.EFCore.Specifications.NorthwindStore<ZoneTree.Sql.EFCore.Specifications.NorthwindMiscellaneous>>",
                "UnknownMethod"));

    public override Task Client_code_using_instance_in_anonymous_type(bool async)
        => AssertFailure(() => base.Client_code_using_instance_in_anonymous_type(async),
            CoreStrings.ClientProjectionCapturingConstantInTree(GetType().FullName!));

    public override Task Client_code_using_instance_method_throws(bool async)
        => AssertFailure(() => base.Client_code_using_instance_method_throws(async),
            CoreStrings.ClientProjectionCapturingConstantInMethodInstance(GetType().FullName!, "InstanceMethod"));

    public override Task Client_code_using_instance_in_static_method(bool async)
        => AssertFailure(() => base.Client_code_using_instance_in_static_method(async),
            CoreStrings.ClientProjectionCapturingConstantInMethodArgument(GetType().FullName!, "StaticMethod"));

    public override Task Entity_equality_through_subquery_composite_key(bool async)
        => AssertFailure(() => base.Entity_equality_through_subquery_composite_key(async),
            CoreStrings.EntityEqualityOnCompositeKeyEntitySubqueryNotSupported("==", nameof(OrderDetail)));

    private static async Task AssertFailure(Func<Task> query, string message)
        => Assert.Equal(message, (await Assert.ThrowsAsync<InvalidOperationException>(query)).Message);

    public override Task Max_on_empty_sequence_throws(bool async)
        => Assert.ThrowsAsync<InvalidOperationException>(() => base.Max_on_empty_sequence_throws(async));

    public override async Task ToListAsync_with_canceled_token()
    {
        using var context = CreateContext();
        var token = new CancellationToken(true);
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => context.Employees.ToListAsync(token));
        Assert.Equal(token, exception.CancellationToken);
        Assert.Contains(CoreEventId.QueryCanceled, Fixture.ListLoggerFactory.Log.Select(l => l.Id));
    }

    // Specify the ordering of nested collections. The upstream assertions
    // expect primary key order even when the query has no inner ORDER BY.
    private sealed record CustomerId(string? Id);

    public override async Task
        Select_DTO_constructor_distinct_with_collection_projection_translated_to_server_with_binding_after_client_eval(bool async)
    {
        using var context = CreateContext();
        var query = context.Set<Order>().Where(o => o.OrderID < 10300)
            .Select(o => new { Key = new CustomerId(o.CustomerID), o.CustomerID }).Distinct()
            .Select(e => new
            {
                e.Key,
                Orders = context.Set<Order>().Where(o => o.CustomerID == e.CustomerID).OrderBy(o => o.OrderID).ToList()
            });
        var rows = async ? await query.ToListAsync() : query.ToList();
        var orders = Fixture.GetExpectedData().Set<Order>();
        var ids = orders.Where(o => o.OrderID < 10300).Select(o => o.CustomerID).Distinct().OrderBy(id => id);
        Assert.Equal(ids, rows.Select(row => row.Key.Id).OrderBy(id => id));
        foreach (var row in rows)
            Assert.Equal(orders.Where(o => o.CustomerID == row.Key.Id).OrderBy(o => o.OrderID), row.Orders);
    }

#if NET10_0
    public override Task Projection_skip_collection_projection(bool async) => ProjectOrders(async, 5, null);
    public override Task Projection_take_collection_projection(bool async) => ProjectOrders(async, null, 10);
    public override Task Projection_skip_take_collection_projection(bool async) => ProjectOrders(async, 5, 10);

    private async Task ProjectOrders(bool async, int? skip, int? take)
    {
        using var context = CreateContext();
        var query = context.Set<Order>().Where(o => o.OrderID < 10300).OrderBy(o => o.OrderID).Select(o => new { Item = o });
        if (skip.HasValue) query = query.Skip(skip.Value);
        if (take.HasValue) query = query.Take(take.Value);
        var products = query.Select(e => new
        {
            e.Item.OrderID,
            ProductIds = e.Item.OrderDetails.OrderBy(d => d.ProductID).Select(d => d.ProductID).ToList()
        });
        var actual = async ? await products.ToListAsync() : products.ToList();
        var expected = Fixture.GetExpectedData().Set<Order>().Where(o => o.OrderID < 10300).OrderBy(o => o.OrderID)
            .Skip(skip ?? 0).Take(take ?? int.MaxValue).ToList();
        Assert.Equal(expected.Select(o => o.OrderID), actual.Select(o => o.OrderID));
        for (var i = 0; i < expected.Count; i++)
            Assert.Equal(expected[i].OrderDetails.Select(d => d.ProductID).OrderBy(id => id), actual[i].ProductIds);
    }
#endif

    public override Task Complex_nested_query_doesnt_try_binding_to_grandparent_when_parent_returns_complex_result(bool async)
        => RequiresApply(() => base.Complex_nested_query_doesnt_try_binding_to_grandparent_when_parent_returns_complex_result(async), "OUTER");

    public override Task Correlated_collection_with_distinct_without_default_identifiers_projecting_columns(bool async)
        => RequiresApply(() => base.Correlated_collection_with_distinct_without_default_identifiers_projecting_columns(async), "OUTER");

    public override Task Correlated_collection_with_distinct_without_default_identifiers_projecting_columns_with_navigation(bool async)
        => RequiresApply(() => base.Correlated_collection_with_distinct_without_default_identifiers_projecting_columns_with_navigation(async), "OUTER");

    public override Task DefaultIfEmpty_in_subquery_nested_filter_order_comparison(bool async)
        => RequiresApply(() => base.DefaultIfEmpty_in_subquery_nested_filter_order_comparison(async), "OUTER");

    public override Task SelectMany_correlated_subquery_hard(bool async)
        => RequiresApply(() => base.SelectMany_correlated_subquery_hard(async), "CROSS");

    public override Task SelectMany_correlated_with_Select_value_type_and_DefaultIfEmpty_in_selector(bool async)
        => RequiresApply(() => base.SelectMany_correlated_with_Select_value_type_and_DefaultIfEmpty_in_selector(async), "OUTER");

    public override Task Select_correlated_subquery_ordered(bool async)
        => RequiresApply(() => base.Select_correlated_subquery_ordered(async), "OUTER");

    public override Task Select_subquery_recursive_trivial(bool async)
        => RequiresApply(() => base.Select_subquery_recursive_trivial(async), "OUTER");
}

public sealed class NorthwindKeyless(NorthwindKeyless.Store store)
    : NorthwindKeylessEntitiesQueryRelationalTestBase<NorthwindKeyless.Store>(store)
{
    public sealed class Store : NorthwindStore<NorthwindKeyless>
    {
        protected override Type ContextType => typeof(ViewContext);

        protected override async Task SeedAsync(NorthwindContext context)
        {
            await base.SeedAsync(context);
            await context.Database.ExecuteSqlRawAsync("""
                CREATE VIEW "Alphabetical list of products" AS
                SELECT ProductID, ProductName, CASE CategoryID
                    WHEN 1 THEN 'Beverages' WHEN 2 THEN 'Condiments' WHEN 3 THEN 'Confections'
                    WHEN 4 THEN 'Dairy Products' WHEN 5 THEN 'Grains/Cereals' WHEN 6 THEN 'Meat/Poultry'
                    WHEN 7 THEN 'Produce' WHEN 8 THEN 'Seafood' END AS CategoryName
                FROM Products WHERE NOT Discontinued
                """);
        }
    }

    public sealed class ViewContext(DbContextOptions options) : NorthwindRelationalContext(options)
    {
        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);
            builder.Entity<Product>().Property(p => p.CategoryID);
            builder.Entity<CustomerQueryWithQueryFilter>().ToSqlQuery("""
                SELECT c.CompanyName, 'A' AS SearchTerm,
                    (SELECT COUNT(*) FROM Orders o WHERE o.CustomerID = c.CustomerID) AS OrderCount
                FROM Customers c
                """);
        }
    }
}

public sealed class NorthwindSplitInclude(NorthwindStore<NorthwindSplitInclude> store)
    : NorthwindSplitIncludeQueryTestBase<NorthwindStore<NorthwindSplitInclude>>(store)
{
    public override Task Filtered_include_with_multiple_ordering(bool async)
        => RequiresApply(() => base.Filtered_include_with_multiple_ordering(async), "CROSS");

    public override Task Include_collection_with_cross_apply_with_filter(bool async)
        => RequiresApply(() => base.Include_collection_with_cross_apply_with_filter(async), "CROSS");

    public override Task Include_collection_with_outer_apply_with_filter(bool async)
        => RequiresApply(() => base.Include_collection_with_outer_apply_with_filter(async), "OUTER");

    public override Task Include_collection_with_outer_apply_with_filter_non_equality(bool async)
        => RequiresApply(() => base.Include_collection_with_outer_apply_with_filter_non_equality(async), "OUTER");
}

public sealed class NorthwindSplitNoTracking(NorthwindStore<NorthwindSplitNoTracking> store)
    : NorthwindSplitIncludeNoTrackingQueryTestBase<NorthwindStore<NorthwindSplitNoTracking>>(store)
{
    public override Task Filtered_include_with_multiple_ordering(bool async)
        => RequiresApply(() => base.Filtered_include_with_multiple_ordering(async), "CROSS");

    public override Task Include_collection_with_cross_apply_with_filter(bool async)
        => RequiresApply(() => base.Include_collection_with_cross_apply_with_filter(async), "CROSS");

    public override Task Include_collection_with_outer_apply_with_filter(bool async)
        => RequiresApply(() => base.Include_collection_with_outer_apply_with_filter(async), "OUTER");

    public override Task Include_collection_with_outer_apply_with_filter_non_equality(bool async)
        => RequiresApply(() => base.Include_collection_with_outer_apply_with_filter_non_equality(async), "OUTER");
}

public sealed class ComplexTypes(ComplexTypes.Store store) : ComplexTypeQueryRelationalTestBase<ComplexTypes.Store>(store)
{
#if NET11_0_OR_GREATER
    public override Task Same_complex_type_projected_twice_with_pushdown_as_part_of_another_projection(bool async)
        => RequiresApply(() => base.Same_complex_type_projected_twice_with_pushdown_as_part_of_another_projection(async), "OUTER");
#endif

    public override Task Same_entity_with_complex_type_projected_twice_with_pushdown_as_part_of_another_projection(bool async)
        => RequiresApply(() => base.Same_entity_with_complex_type_projected_twice_with_pushdown_as_part_of_another_projection(async), "OUTER");

    public sealed class Store : ComplexTypeQueryRelationalFixtureBase
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    }
}

public sealed class ManyToManyStore<TSuite> : ManyToManyQueryRelationalFixture
{
    protected override string StoreName => typeof(TSuite).Name;
    protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;

    public override DbContextOptionsBuilder AddOptions(DbContextOptionsBuilder builder)
    {
        if (typeof(TSuite) == typeof(ManyToManySplit) || typeof(TSuite) == typeof(ManyToManySplitNoTracking))
            new ZoneTreeSqlDbContextOptionsBuilder(builder).UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery);
        return base.AddOptions(builder);
    }
}

public sealed class ManyToManyQueries(ManyToManyStore<ManyToManyQueries> store)
    : ManyToManyQueryRelationalTestBase<ManyToManyStore<ManyToManyQueries>>(store)
{
    public override Task Filtered_include_skip_navigation_order_by_skip_take_then_include_skip_navigation_where(bool async)
        => RequiresApply(() => base.Filtered_include_skip_navigation_order_by_skip_take_then_include_skip_navigation_where(async), "OUTER");

    public override Task Filtered_include_skip_navigation_order_by_skip_take_then_include_skip_navigation_where_EF_Property(bool async)
        => RequiresApply(() => base.Filtered_include_skip_navigation_order_by_skip_take_then_include_skip_navigation_where_EF_Property(async), "OUTER");
}

public sealed class ManyToManyNoTracking(ManyToManyStore<ManyToManyNoTracking> store)
    : ManyToManyNoTrackingQueryRelationalTestBase<ManyToManyStore<ManyToManyNoTracking>>(store)
{
    public override Task Filtered_include_skip_navigation_order_by_skip_take_then_include_skip_navigation_where(bool async)
        => RequiresApply(() => base.Filtered_include_skip_navigation_order_by_skip_take_then_include_skip_navigation_where(async), "OUTER");

    public override Task Filtered_include_skip_navigation_order_by_skip_take_then_include_skip_navigation_where_EF_Property(bool async)
        => RequiresApply(() => base.Filtered_include_skip_navigation_order_by_skip_take_then_include_skip_navigation_where_EF_Property(async), "OUTER");
}

public sealed class ManyToManySplit(ManyToManyStore<ManyToManySplit> store)
    : ManyToManyQueryRelationalTestBase<ManyToManyStore<ManyToManySplit>>(store);

public sealed class ManyToManySplitNoTracking(ManyToManyStore<ManyToManySplitNoTracking> store)
    : ManyToManyNoTrackingQueryRelationalTestBase<ManyToManyStore<ManyToManySplitNoTracking>>(store);
