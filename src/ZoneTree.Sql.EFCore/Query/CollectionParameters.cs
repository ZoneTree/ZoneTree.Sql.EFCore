using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

namespace ZoneTree.Sql.EFCore;

internal sealed class ProcessorFactory(RelationalParameterBasedSqlProcessorDependencies dependencies)
    : IRelationalParameterBasedSqlProcessorFactory
{
    public RelationalParameterBasedSqlProcessor Create(RelationalParameterBasedSqlProcessorParameters parameters)
        => new Processor(dependencies, parameters);

    private sealed class Processor(RelationalParameterBasedSqlProcessorDependencies dependencies,
        RelationalParameterBasedSqlProcessorParameters parameters) : RelationalParameterBasedSqlProcessor(dependencies, parameters)
    {
        protected override Expression ProcessSqlNullability(Expression queryExpression, ParametersCacheDecorator decorator)
            => new Nullability(Dependencies, Parameters).Process(queryExpression, decorator);
    }

    private sealed class Nullability(RelationalParameterBasedSqlProcessorDependencies dependencies,
        RelationalParameterBasedSqlProcessorParameters parameters) : SqlNullabilityProcessor(dependencies, parameters)
    {
        // Preserve the single collection slot for native lists. EF expands the
        // other shapes and applies its normal C# null compensation, including NOT IN.
        protected override SqlExpression VisitIn(InExpression expression, bool allowOptimizedExpansion, out bool nullable)
        {
            if (expression is { ValuesParameter: { } list, Item: ColumnExpression { IsNullable: false } column }
                && list.TranslationMode != ParameterTranslationMode.Constant
                && CollectionParameterTranslationMode != ParameterTranslationMode.Constant
                && list.TypeMapping?.ElementTypeMapping is { Converter: null } element
                && column.TypeMapping?.Converter == null
                && (IsNativeList(list.Type, element.ClrType) || (!UseRelationalNulls &&
                    element.ClrType == typeof(string) && typeof(IReadOnlyList<string>).IsAssignableFrom(list.Type)))
                && !ParametersDecorator.IsNull(list.Name))
            {
                nullable = false;
                return expression;
            }
            return base.VisitIn(expression, allowOptimizedExpansion, out nullable);
        }

        private static bool IsNativeList(Type type, Type element)
        {
            bool Is<T>() => element == typeof(T) && typeof(IReadOnlyList<T>).IsAssignableFrom(type);
            return Is<int>() || Is<long>() || Is<short>() || Is<uint>() || Is<ushort>() || Is<bool>() ||
                Is<Guid>() || Is<decimal>() || Is<DateOnly>() || Is<TimeOnly>() || Is<DateTime>();
        }
    }
}
