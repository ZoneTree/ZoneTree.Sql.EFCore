using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ZoneTree.Sql.EFCore.LookupBenchmarks;

internal static class Program
{
    private static void Main(string[] args)
    {
        var count = Benchmark.Start(args);
        var settings = Environment.GetEnvironmentVariable("POSTGRES_BENCHMARK_DATABASE")
            ?? throw new InvalidOperationException("Set POSTGRES_BENCHMARK_DATABASE to a test database.");
        using var connection = new NpgsqlConnection(settings);
        connection.Open();
        Benchmark.Seed(connection, temporary: true);
        var options = new DbContextOptionsBuilder<Catalog>().UseNpgsql(connection).Options;
        Benchmark.Measure("PostgreSQL EF", count, options);
    }
}

public sealed partial class Catalog
{
    protected override void OnConfiguring(DbContextOptionsBuilder builder)
    {
        if (!builder.IsConfigured) builder.UseNpgsql("Host=localhost");
    }
}
