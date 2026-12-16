using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Xunit;

namespace ZoneTree.Sql.EFCore.Specifications;

public sealed class BuiltInTypes(BuiltInTypes.Store fixture) : BuiltInDataTypesTestBase<BuiltInTypes.Store>(fixture)
{
    public sealed class Store : BuiltInDataTypesFixtureBase, ITestSqlLoggerFactory
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
        public TestSqlLoggerFactory TestSqlLoggerFactory => (TestSqlLoggerFactory)ListLoggerFactory;
        public override bool StrictEquality => true;
        public override bool SupportsAnsi => false;
        public override bool SupportsUnicodeToAnsiConversion => true;
        public override bool SupportsLargeStringComparisons => true;
        public override bool SupportsDecimalComparisons => true;
        public override bool SupportsBinaryKeys => true;
        public override DateTime DefaultDateTime => default;
        public override bool PreservesDateTimeKind => false;
    }
}

public sealed class ProviderConversions(ProviderConversions.Store fixture) : ConvertToProviderTypesTestBase<ProviderConversions.Store>(fixture)
{
    public sealed class Store : ConvertToProviderTypesFixtureBase, ITestSqlLoggerFactory
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
        public TestSqlLoggerFactory TestSqlLoggerFactory => (TestSqlLoggerFactory)ListLoggerFactory;
        public override bool StrictEquality => true;
        public override bool SupportsAnsi => false;
        public override bool SupportsUnicodeToAnsiConversion => true;
        public override bool SupportsLargeStringComparisons => true;
        public override bool SupportsDecimalComparisons => true;
        public override bool SupportsBinaryKeys => true;
        public override DateTime DefaultDateTime => default;
        public override bool PreservesDateTimeKind => true;
    }
}

public sealed class CustomConversions(CustomConversions.Store fixture) : CustomConvertersTestBase<CustomConversions.Store>(fixture)
{
    // The converter serializes the whole list as comma-separated text.
    // EF cannot translate element membership through a scalar converter.
    public override void Value_conversion_on_enum_collection_contains()
        => Assert.Contains("Enumerable.Contains",
            Assert.Throws<InvalidOperationException>(base.Value_conversion_on_enum_collection_contains).Message);

    public sealed class Store : CustomConvertersFixtureBase, ITestSqlLoggerFactory
    {
        protected override void OnModelCreating(ModelBuilder builder, DbContext context)
        {
            base.OnModelCreating(builder, context);
            var comparer = new CaseInsensitiveValueComparer();
            builder.Entity<StringKeyDataType>().Property(e => e.Id).UseCollation("NOCASE").Metadata.SetValueComparer(comparer);
            builder.Entity<StringForeignKeyDataType>().Property(e => e.StringKeyDataTypeId)
                .UseCollation("NOCASE").Metadata.SetValueComparer(comparer);
        }

        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
        public TestSqlLoggerFactory TestSqlLoggerFactory => (TestSqlLoggerFactory)ListLoggerFactory;
        public override bool StrictEquality => true;
        public override bool SupportsAnsi => false;
        public override bool SupportsUnicodeToAnsiConversion => true;
        public override bool SupportsLargeStringComparisons => true;
        public override bool SupportsDecimalComparisons => true;
        public override bool SupportsBinaryKeys => true;
        public override DateTime DefaultDateTime => default;
        public override bool PreservesDateTimeKind => true;
    }
}

public sealed class ConverterRoundTrips(ConverterRoundTrips.Store fixture) : ValueConvertersEndToEndTestBase<ConverterRoundTrips.Store>(fixture)
{
    public sealed class Store : ValueConvertersEndToEndFixtureBase, ITestSqlLoggerFactory
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
        public TestSqlLoggerFactory TestSqlLoggerFactory => (TestSqlLoggerFactory)ListLoggerFactory;

        protected override void OnModelCreating(ModelBuilder builder, DbContext context)
        {
            base.OnModelCreating(builder, context);
            var entity = builder.Entity<ConvertingEntity>();
            entity.Property(x => x.NullableListOfInt).HasDefaultValue(new List<int>());
            entity.Property(x => x.ListOfInt).HasDefaultValue(new List<int>());
            entity.Property(x => x.NullableEnumerableOfInt).HasDefaultValue(Enumerable.Empty<int>());
            entity.Property(x => x.EnumerableOfInt).HasDefaultValue(Enumerable.Empty<int>());
        }
    }
}
