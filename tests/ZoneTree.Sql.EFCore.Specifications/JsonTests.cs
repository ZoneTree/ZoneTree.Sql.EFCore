using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Microsoft.EntityFrameworkCore.TestModels.JsonQuery;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Microsoft.EntityFrameworkCore.Update;
using Xunit;
using static ZoneTree.Sql.EFCore.Specifications.QueryAssertions;

namespace ZoneTree.Sql.EFCore.Specifications;

internal static class JsonModel
{
    private sealed class NestedConverter<T>(ValueConverter inner) : ValueConverter<T, string>(
        value => (string)inner.ConvertToProvider(value)!, value => (T)inner.ConvertFromProvider(value)!) where T : class;

    private static ValueConverter Converter(Type type, RelationalTypeMapping mapping)
        => (ValueConverter)Activator.CreateInstance(typeof(NestedConverter<>).MakeGenericType(type), mapping.Converter!)!;

    // Map nested lists as scalar values with EF's collection converter and
    // structural snapshot comparer. Relational LINQ traversal of nested lists
    // is not available, but a change to an inner list must still be persisted.
    internal static void Configure(ModelBuilder builder, DbContext context)
    {
        var mappings = context.GetService<IRelationalTypeMappingSource>();
        var entity = builder.Entity<JsonEntityAllTypes>();
        var reference = entity.OwnsOne(x => x.Reference);
        var collection = entity.OwnsMany(x => x.Collection);
        foreach (var property in typeof(JsonEntityAllTypes).GetProperties())
        {
            if (!property.Name.EndsWith("CollectionCollection", StringComparison.Ordinal)) continue;
            var scalar = mappings.GetMapping(property.PropertyType);
            entity.Property(property.Name).HasConversion(Converter(property.PropertyType, scalar), scalar.Comparer);
            var ownedType = typeof(JsonOwnedAllTypes).GetProperty(property.Name)!.PropertyType;
            var owned = mappings.GetMapping(ownedType);
            reference.Property(property.Name).HasConversion(Converter(ownedType, owned), owned.Comparer);
            collection.Property(property.Name).HasConversion(Converter(ownedType, owned), owned.Comparer);
        }
    }
}

public sealed class PrimitiveCollections(PrimitiveCollections.Store fixture)
    : PrimitiveCollectionsQueryRelationalTestBase<PrimitiveCollections.Store>(fixture)
{
    public override Task Column_collection_SelectMany()
        => RequiresApply(base.Column_collection_SelectMany, "CROSS");

    public override Task Column_collection_SelectMany_with_Select_to_anonymous_type()
        => RequiresApply(base.Column_collection_SelectMany_with_Select_to_anonymous_type, "CROSS");

    public override Task Column_collection_SelectMany_with_filter()
        => RequiresApply(base.Column_collection_SelectMany_with_filter, "CROSS");

#if NET11_0_OR_GREATER
    public override Task Inline_collection_SelectMany_with_unreferenced_collection_value()
        => RequiresApply(base.Inline_collection_SelectMany_with_unreferenced_collection_value, "CROSS");
#endif

    public override Task Project_collection_of_datetimes_filtered()
        => RequiresApply(base.Project_collection_of_datetimes_filtered, "OUTER");

    public override Task Project_collection_of_ints_ordered()
        => RequiresApply(base.Project_collection_of_ints_ordered, "OUTER");

    public override Task Project_collection_of_ints_with_ToList_and_FirstOrDefault()
        => RequiresApply(base.Project_collection_of_ints_with_ToList_and_FirstOrDefault, "OUTER");

    public override async Task Project_collection_of_ints_with_distinct()
        => Assert.Equal(RelationalStrings.InsufficientInformationToIdentifyElementOfCollectionJoin,
            (await Assert.ThrowsAsync<InvalidOperationException>(base.Project_collection_of_ints_with_distinct)).Message);

    public override Task Project_collection_of_nullable_ints_with_paging()
        => RequiresApply(base.Project_collection_of_nullable_ints_with_paging, "OUTER");

    public override Task Project_collection_of_nullable_ints_with_paging2()
        => RequiresApply(base.Project_collection_of_nullable_ints_with_paging2, "OUTER");

    public override Task Project_collection_of_nullable_ints_with_paging3()
        => RequiresApply(base.Project_collection_of_nullable_ints_with_paging3, "OUTER");

    public override Task Project_empty_collection_of_nullables_and_collection_only_containing_nulls()
        => RequiresApply(base.Project_empty_collection_of_nullables_and_collection_only_containing_nulls, "OUTER");

    public override Task Project_inline_collection_with_Union()
        => RequiresApply(base.Project_inline_collection_with_Union, "OUTER");

    public override Task Project_multiple_collections()
        => RequiresApply(base.Project_multiple_collections, "OUTER");

#if NET11_0_OR_GREATER
    protected override DbContextOptionsBuilder SetParameterizedCollectionMode(DbContextOptionsBuilder builder,
        ParameterTranslationMode mode)
    {
        new ZoneTreeSqlDbContextOptionsBuilder(builder).UseParameterizedCollectionMode(mode);
        return builder;
    }
#endif

    public sealed class Store : PrimitiveCollectionsQueryFixtureBase, ITestSqlLoggerFactory
    {
        public TestSqlLoggerFactory TestSqlLoggerFactory => (TestSqlLoggerFactory)ListLoggerFactory;
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    }
}

public sealed class JsonUpdates(JsonUpdates.Store fixture) : JsonUpdateTestBase<JsonUpdates.Store>(fixture)
{
    protected override void ClearLog() => Fixture.TestSqlLoggerFactory.Clear();

    public sealed class Store : JsonUpdateFixtureBase
    {
        protected override void OnModelCreating(ModelBuilder builder, DbContext context)
        {
            base.OnModelCreating(builder, context);
            JsonModel.Configure(builder, context);
            builder.Entity<JsonEntityAllTypes>().Navigation(e => e.Reference).IsRequired(false);
        }

        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    }
}

public sealed class ComplexJsonUpdates(ComplexJsonUpdates.Store fixture)
    : ComplexCollectionJsonUpdateTestBase<ComplexJsonUpdates.Store>(fixture)
{
    public sealed class Store : ComplexCollectionJsonUpdateFixtureBase
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    }
}

public sealed partial class JsonQueries(JsonQueries.Store fixture) : JsonQueryRelationalTestBase<JsonQueries.Store>(fixture)
{
#if NET11_0_OR_GREATER
    public override Task Entity_including_collection_with_json_and_separate_json_projection_AsNoTrackingWithIdentityResolution(bool async)
        => RequiresApply(() => base.Entity_including_collection_with_json_and_separate_json_projection_AsNoTrackingWithIdentityResolution(async), "OUTER");
#endif

    public override Task Json_branch_collection_distinct_and_other_collection(bool async)
        => RequiresApply(() => base.Json_branch_collection_distinct_and_other_collection(async), "OUTER");

    public override Task Json_collection_Select_entity_in_anonymous_object_ElementAt(bool async)
        => RequiresApply(() => base.Json_collection_Select_entity_in_anonymous_object_ElementAt(async), "OUTER");

    public override Task Json_collection_Select_entity_with_initializer_ElementAt(bool async)
        => RequiresApply(() => base.Json_collection_Select_entity_with_initializer_ElementAt(async), "OUTER");

    public override Task Json_collection_distinct_in_projection(bool async)
        => RequiresApply(() => base.Json_collection_distinct_in_projection(async), "OUTER");

    public override Task Json_collection_filter_in_projection(bool async)
        => RequiresApply(() => base.Json_collection_filter_in_projection(async), "OUTER");

    public override Task Json_collection_in_projection_with_anonymous_projection_of_scalars(bool async)
        => RequiresApply(() => base.Json_collection_in_projection_with_anonymous_projection_of_scalars(async), "OUTER");

    public override Task Json_collection_in_projection_with_composition_where_and_anonymous_projection_of_primitive_arrays(bool async)
        => RequiresApply(() => base.Json_collection_in_projection_with_composition_where_and_anonymous_projection_of_primitive_arrays(async), "OUTER");

    public override Task Json_collection_in_projection_with_composition_where_and_anonymous_projection_of_scalars(bool async)
        => RequiresApply(() => base.Json_collection_in_projection_with_composition_where_and_anonymous_projection_of_scalars(async), "OUTER");

    public override Task Json_collection_index_in_projection_using_untranslatable_client_method(bool async)
        => AssertTranslationFailed(() => base.Json_collection_index_in_projection_using_untranslatable_client_method(async));

    public override Task Json_collection_index_in_projection_using_untranslatable_client_method2(bool async)
        => AssertTranslationFailed(() => base.Json_collection_index_in_projection_using_untranslatable_client_method2(async));

    public override Task Json_collection_leaf_filter_in_projection(bool async)
        => RequiresApply(() => base.Json_collection_leaf_filter_in_projection(async), "OUTER");

    public override Task Json_collection_of_primitives_SelectMany(bool async)
        => RequiresApply(() => base.Json_collection_of_primitives_SelectMany(async), "CROSS");

    public override Task Json_collection_skip_take_in_projection(bool async)
        => RequiresApply(() => base.Json_collection_skip_take_in_projection(async), "OUTER");

    public override Task Json_collection_skip_take_in_projection_project_into_anonymous_type(bool async)
        => RequiresApply(() => base.Json_collection_skip_take_in_projection_project_into_anonymous_type(async), "OUTER");

    public override Task Json_collection_skip_take_in_projection_with_json_reference_access_as_final_operation(bool async)
        => RequiresApply(() => base.Json_collection_skip_take_in_projection_with_json_reference_access_as_final_operation(async), "OUTER");

    public override Task Json_leaf_collection_distinct_and_other_collection(bool async)
        => RequiresApply(() => base.Json_leaf_collection_distinct_and_other_collection(async), "OUTER");

    public override Task Json_multiple_collection_projections(bool async)
        => RequiresApply(() => base.Json_multiple_collection_projections(async), "OUTER");

    public override Task Json_nested_collection_anonymous_projection_in_projection(bool async)
        => RequiresApply(() => base.Json_nested_collection_anonymous_projection_in_projection(async), "OUTER");

    public override Task Json_nested_collection_anonymous_projection_of_primitives_in_projection_NoTrackingWithIdentityResolution(bool async)
        => RequiresApply(() => base.Json_nested_collection_anonymous_projection_of_primitives_in_projection_NoTrackingWithIdentityResolution(async), "OUTER");

    public override Task Json_nested_collection_filter_in_projection(bool async)
        => RequiresApply(() => base.Json_nested_collection_filter_in_projection(async), "OUTER");

#if NET11_0_OR_GREATER
    public override Task SelectMany_over_primitive_collection_nested_in_complex_collection_inside_json_column()
        => RequiresApply(base.SelectMany_over_primitive_collection_nested_in_complex_collection_inside_json_column, "CROSS");
#endif

    public sealed class Store : JsonQueryRelationalFixture
    {
        protected override void OnModelCreating(ModelBuilder builder, DbContext context)
        {
            base.OnModelCreating(builder, context);
            JsonModel.Configure(builder, context);
        }

        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    }
}
