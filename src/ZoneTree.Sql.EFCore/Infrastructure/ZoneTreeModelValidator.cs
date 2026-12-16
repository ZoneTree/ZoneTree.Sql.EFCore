namespace ZoneTree.Sql.EFCore;

internal sealed class ZoneTreeModelValidator(ModelValidatorDependencies dependencies,
    RelationalModelValidatorDependencies relational) : RelationalModelValidator(dependencies, relational)
{
    public override void Validate(IModel model, IDiagnosticsLogger<DbLoggerCategory.Model.Validation> logger)
    {
        base.Validate(model, logger);
        if (model.GetDefaultSchema() != null)
            throw new NotSupportedException("ZoneTree.Sql has no schemas.");
        if (model.GetSequences().Any())
            throw new NotSupportedException("ZoneTree.Sql does not support sequences. Use a generated integer primary key or a client key.");
        foreach (var entity in model.GetEntityTypes())
        {
            if (entity.GetSchema() != null || entity.GetViewSchema() != null
                || entity.GetMappingFragments().Any(f => f.StoreObject.Schema != null))
                throw new NotSupportedException($"ZoneTree.Sql does not support named schemas on '{entity.DisplayName()}'.");
            if (entity.GetInsertStoredProcedure() != null || entity.GetUpdateStoredProcedure() != null ||
                entity.GetDeleteStoredProcedure() != null)
                throw new NotSupportedException($"ZoneTree.Sql does not support stored procedures on '{entity.DisplayName()}'.");
        }
    }
}
