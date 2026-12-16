using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ZoneTree.Sql.EFCore.Specifications;

// EF reports new gaps and lost suites. Keep the outstanding upstream base
// classes explicit so a package upgrade cannot silently grow this list.
public sealed class Compliance : RelationalComplianceTestBase
{
    protected override Assembly TargetAssembly => typeof(Compliance).Assembly;

    protected override ICollection<Type> IgnoredTestBases
        => field ??= ReadBaseline();

    private HashSet<Type> ReadBaseline()
    {
        var available = GetBaseTestClasses().ToDictionary(t => t.FullName!);
        var uncovered = new HashSet<Type>();
        foreach (var resource in new[] { "Uncovered.common.txt", "Uncovered.version.txt" })
        {
            using var reader = new StreamReader(TargetAssembly.GetManifestResourceStream(resource)!);
            while (reader.ReadLine() is { } name)
            {
                if (!available.TryGetValue(name, out var type))
                    throw new InvalidOperationException($"Remove or rename stale entry {name} in {resource}.");
                if (!uncovered.Add(type))
                    throw new InvalidOperationException($"Duplicate coverage entry for {name}.");
            }
        }
        return uncovered;
    }

    [Fact]
    public void Implemented_suites_are_removed_from_the_baseline()
    {
        var implemented = new HashSet<Type>();
        foreach (var test in TargetAssembly.ExportedTypes.Where(t => !t.IsAbstract))
        {
            for (var type = test.BaseType; type != null; type = type.BaseType)
                implemented.Add(type.IsGenericType ? type.GetGenericTypeDefinition() : type);
        }

        Assert.Empty(IgnoredTestBases.Intersect(implemented));
    }
}
