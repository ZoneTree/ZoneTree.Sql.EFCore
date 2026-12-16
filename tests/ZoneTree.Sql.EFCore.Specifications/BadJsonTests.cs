using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ZoneTree.Sql.EFCore.Specifications;

public sealed class BadJson : BadDataJsonDeserializationTestBase
{
    // No spatial type mapping is installed. Model validation precedes reading.
    public override void Throws_for_bad_point_as_GeoJson(string json)
        => Assert.Contains("PointType.Point", Assert.Throws<InvalidOperationException>(
            () => base.Throws_for_bad_point_as_GeoJson(json)).Message);

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        => base.OnConfiguring(optionsBuilder.UseZoneTreeSql("Data Source=:memory:"));
}
