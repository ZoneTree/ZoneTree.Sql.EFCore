using System.Linq.Expressions;
using NUnit.Framework;

namespace ZoneTree.Sql.EFCore.Tests;

public class PrecompiledQueryTests
{
    [Test]
    public void ParameterEvaluationReadsCurrentFieldsAndPreservesConversions()
    {
        int? id = 5;
        Expression<Func<object?>> captured = () => id;
        var value = ZoneTreePrecompiledQuery.Evaluate(captured, preferInterpretation: true);
        Assert.That(value(), Is.EqualTo(5));
        id = null;
        Assert.That(value(), Is.Null);
        id = 7;
        var converted = ZoneTreePrecompiledQuery.Evaluate(() => (long)(id.Value + 1), preferInterpretation: true);
        Assert.That(converted(), Is.TypeOf<long>().And.EqualTo(8L));
    }
}
