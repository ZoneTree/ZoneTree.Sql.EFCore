using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;

namespace ZoneTree.Sql.EFCore.LookupBenchmarks;

internal static class Program
{
    private static void Main(string[] args)
    {
        var count = Benchmark.Start(args);
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        Benchmark.Seed(connection);
        var options = new DbContextOptionsBuilder<Catalog>().UseSqlite(connection).Options;
        Benchmark.Measure("SQLite EF", count, options);
    }
}

public sealed partial class Catalog
{
    protected override void OnConfiguring(DbContextOptionsBuilder builder)
    {
        if (!builder.IsConfigured) builder.UseSqlite("Data Source=:memory:");
    }
}
