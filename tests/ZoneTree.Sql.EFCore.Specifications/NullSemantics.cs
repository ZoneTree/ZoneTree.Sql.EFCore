using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.TestModels.NullSemanticsModel;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.TestUtilities;

namespace ZoneTree.Sql.EFCore.Specifications;

public sealed class NullSemantics(NullSemantics.FixtureType fixture)
    : NullSemanticsQueryTestBase<NullSemantics.FixtureType>(fixture)
{
    protected override NullSemanticsContext CreateContext(bool useRelationalNulls = false)
    {
        var builder = new DbContextOptionsBuilder(Fixture.CreateOptions());
        new ZoneTreeSqlDbContextOptionsBuilder(builder).UseRelationalNulls(useRelationalNulls);
        return new NullSemanticsContext(builder.UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking).Options);
    }

    public sealed class FixtureType : NullSemanticsQueryFixtureBase
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    }
}
