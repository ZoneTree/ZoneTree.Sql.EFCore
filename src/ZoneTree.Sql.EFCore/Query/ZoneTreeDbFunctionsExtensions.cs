namespace Microsoft.EntityFrameworkCore;

/// <summary>Server-side ZoneTree.Sql JSON operations. Paths are SQL values and can be parameterized.</summary>
public static class ZoneTreeDbFunctionsExtensions
{
    /// <summary>Returns a scalar as text or a JSON fragment. Missing paths return null.</summary>
    public static string? JsonExtract(this DbFunctions _, string? json, string path) => throw ServerOnly();
    public static string? JsonType(this DbFunctions _, string? json, string path) => throw ServerOnly();
    public static int? JsonArrayLength(this DbFunctions _, string? json, string path) => throw ServerOnly();
    public static bool? JsonValid(this DbFunctions _, string? json) => throw ServerOnly();
    public static string? JsonPatch(this DbFunctions _, string? json, string patch) => throw ServerOnly();

    private static InvalidOperationException ServerOnly() => new("Use this JSON function inside a ZoneTree.Sql LINQ query.");
}
