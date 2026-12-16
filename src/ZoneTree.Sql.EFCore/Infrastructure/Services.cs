using Microsoft.EntityFrameworkCore.Metadata.Conventions.Infrastructure;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Microsoft.Extensions.DependencyInjection;

public static class ZoneTreeSqlServiceCollectionExtensions
{
    public static IServiceCollection AddEntityFrameworkZoneTreeSql(this IServiceCollection services)
    {
        new EntityFrameworkRelationalServicesBuilder(services)
            .TryAdd<LoggingDefinitions, Definitions>()
            .TryAdd<IDatabaseProvider, DatabaseProvider<ZoneTreeSqlOptionsExtension>>()
            .TryAdd<IProviderConventionSetBuilder, Conventions>()
            .TryAdd<IModelValidator, ZoneTreeModelValidator>()
            .TryAdd<IExceptionDetector, ZoneTreeExceptionDetector>()
            .TryAdd<IConcurrencyDetector, ZoneTreeConcurrencyDetector>()
            .TryAdd<IRelationalConnection, ZoneTreeConnection>()
            .TryAdd<IRelationalCommandBuilderFactory, CommandBuilderFactory>()
            .TryAdd<IRelationalDatabaseCreator, ZoneTreeDatabaseCreator>()
            .TryAdd<IRelationalTypeMappingSource, ZoneTreeTypeMappingSource>()
            .TryAdd<ISqlGenerationHelper, SqlHelper>()
            .TryAdd<IQueryCompilationContextFactory, CompilationFactory>()
#pragma warning disable EF9100
            .TryAdd<IRelationalLiftableConstantFactory, CommandConstantFactory>()
#pragma warning restore EF9100
            .TryAdd<IQuerySqlGeneratorFactory, ZoneTreeQueryGeneratorFactory>()
            .TryAdd<IShapedQueryCompilingExpressionVisitorFactory, ZoneTreeShaperFactory>()
            .TryAdd<IRelationalSqlTranslatingExpressionVisitorFactory, ScalarVisitorFactory>()
            .TryAdd<IQueryableMethodTranslatingExpressionVisitorFactory, CollectionVisitorFactory>()
            .TryAdd<IMemberTranslatorProvider, Members>()
            .TryAdd<IMethodCallTranslatorProvider, Methods>()
            .TryAdd<IRelationalParameterBasedSqlProcessorFactory, ProcessorFactory>()
            .TryAdd<IUpdateSqlGenerator, WriteGenerator>()
            .TryAdd<IModificationCommandBatchFactory, BatchFactory>()
            .TryAdd<IHistoryRepository, ZoneTreeHistoryRepository>()
            .TryAdd<IMigrationsSqlGenerator, ZoneTreeMigrationsSqlGenerator>()
            .TryAdd<IMigrationsModelDiffer, ZoneTreeModelDiffer>()
            .TryAdd<IMigrator, ZoneTreeMigrator>()
            .TryAddCoreServices();
#pragma warning disable EF1001
        services.TryAddScoped<Microsoft.EntityFrameworkCore.Migrations.Internal.Migrator>();
        services.TryAddScoped<Microsoft.EntityFrameworkCore.Migrations.Internal.MigrationsModelDiffer>();
#pragma warning restore EF1001
        return services;
    }

    private sealed class Definitions : RelationalLoggingDefinitions;

    private sealed class Conventions(ProviderConventionSetBuilderDependencies dependencies,
        RelationalConventionSetBuilderDependencies relational)
        : RelationalConventionSetBuilder(dependencies, relational);

    private sealed class SqlHelper(RelationalSqlGenerationHelperDependencies dependencies)
        : RelationalSqlGenerationHelper(dependencies)
    {
        public override string StartTransactionStatement => "BEGIN TRANSACTION;";
    }
}
