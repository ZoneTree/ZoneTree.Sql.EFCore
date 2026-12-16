using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.DependencyInjection;
using ZoneTree.Sql.Client;

[assembly: DesignTimeProviderServices("ZoneTree.Sql.EFCore.ZoneTreeServerDesignServices")]

namespace ZoneTree.Sql.EFCore;

public sealed class ZoneTreeServerDesignServices : IDesignTimeServices
{
    public void ConfigureDesignTimeServices(IServiceCollection services)
        => ZoneTreeDesignServices.Configure(services, ZoneTreeSqlClientFactory.Instance,
            typeof(ZoneTreeSqlServerDbContextOptionsExtensions), nameof(ZoneTreeSqlServerDbContextOptionsExtensions.UseZoneTreeSqlServer));
}
