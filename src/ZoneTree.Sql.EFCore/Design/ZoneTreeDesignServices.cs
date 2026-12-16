using System.Reflection;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Scaffolding;

[assembly: DesignTimeProviderServices("ZoneTree.Sql.EFCore.ZoneTreeDesignServices")]

namespace ZoneTree.Sql.EFCore;

public sealed class ZoneTreeDesignServices : IDesignTimeServices
{
    public void ConfigureDesignTimeServices(IServiceCollection services)
        => Configure(services, ZoneTreeSqlFactory.Instance, typeof(ZoneTreeSqlDbContextOptionsExtensions),
            nameof(ZoneTreeSqlDbContextOptionsExtensions.UseZoneTreeSql));

    internal static void Configure(IServiceCollection services, DbProviderFactory factory, Type extensions, string method)
    {
        services.AddEntityFrameworkZoneTreeSql();
        var useProvider = extensions.GetRuntimeMethod(method,
            [typeof(DbContextOptionsBuilder), typeof(string), typeof(Action<ZoneTreeSqlDbContextOptionsBuilder>)])!;
        services.AddScoped<IDatabaseModelFactory>(_ => new ZoneTreeDatabaseModelFactory(factory));
        services.AddSingleton<IProviderConfigurationCodeGenerator>(s =>
            new CodeGenerator(s.GetRequiredService<ProviderCodeGeneratorDependencies>(), useProvider));
        new EntityFrameworkRelationalDesignServicesBuilder(services)
            .TryAdd<IAnnotationCodeGenerator, ZoneTreeAnnotationCodeGenerator>()
            .TryAddCoreServices();
    }

    private sealed class CodeGenerator(ProviderCodeGeneratorDependencies dependencies, MethodInfo useProvider)
        : ProviderCodeGenerator(dependencies)
    {
        public override MethodCallCodeFragment GenerateUseProvider(string connectionString, MethodCallCodeFragment? providerOptions)
            => new(useProvider, providerOptions == null ? [connectionString]
                : [connectionString, new NestedClosureCodeFragment("o", providerOptions)]);
    }
}
