using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;

namespace ZoneTree.Sql.EFCore.LookupBenchmarks;

// EF precompiles all LINQ expressions in a project for its context. Each
// provider builds this same source in a separate single-context project.
public sealed partial class Catalog : DbContext
{
    public Catalog() { }
    public Catalog(DbContextOptions<Catalog> options) : base(options) { }
    public DbSet<Item> Items => Set<Item>();
}

public sealed class Item
{
    public int Id { get; set; }
    public int Score { get; set; }
}

internal static class Benchmark
{
    public static int Start(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var count = args.Length == 0 ? 20_000 : int.Parse(args[0]);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
#if COMPILED_LOOKUP
        const string mode = "JIT EF.CompileQuery";
#else
        var mode = RuntimeFeature.IsDynamicCodeCompiled ? "JIT" : "Native AOT";
#endif
        Console.WriteLine($"{mode} {Environment.Version}, " +
            $"{count} lookups, 2000 warmups, one open connection per database");
        Console.WriteLine($"{"Workload",-30} {"p50 ns",10} {"p99 ns",10} {"B/op",10} {"checksum",14}");
        return count;
    }

    public static void Measure(string label, int count, DbContextOptions<Catalog> options)
    {
        using var db = new Catalog(options);
#if COMPILED_LOOKUP
        var lookup = EF.CompileQuery((Catalog context, int id) =>
            context.Items.AsNoTracking().Where(p => p.Id == id).Select(p => p.Score).Single());
        Run(label, count, id => lookup(db, id));
#else
        Run(label, count, key =>
        {
            // EF's query precompiler expects a captured local.
            var id = key;
            return db.Items.AsNoTracking().Where(p => p.Id == id).Select(p => p.Score).Single();
        });
#endif
    }

    public static void Seed(DbConnection connection, bool temporary = false)
    {
        using var command = connection.CreateCommand();
        command.CommandText = (temporary ? "CREATE TEMP TABLE" : "CREATE TABLE") +
            " \"Items\" (\"Id\" INTEGER PRIMARY KEY, \"Score\" INTEGER NOT NULL)";
        command.ExecuteNonQuery();
        command.CommandText = "INSERT INTO \"Items\" (\"Id\", \"Score\") VALUES " +
            string.Join(',', Enumerable.Range(1, 1050).Select(i => $"({i},{i * 2})"));
        command.ExecuteNonQuery();
    }

    public static void Run(string label, int count, Func<int, int> lookup)
    {
        for (int i = 0; i < 2000; ++i)
        {
            var id = 1 + i % 1000;
            if (lookup(id) != id * 2) throw new InvalidOperationException($"Incorrect result for {label}, id {id}");
        }
        var timings = new long[count];
        long sum = 0;
        var startBytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < count; ++i)
        {
            var start = Stopwatch.GetTimestamp();
            sum += lookup(1 + i % 1000);
            timings[i] = Stopwatch.GetTimestamp() - start;
        }
        var allocated = (GC.GetAllocatedBytesForCurrentThread() - startBytes) / (double)count;
        var remainder = count % 1000;
        if (sum != count / 1000 * 1_001_000L + remainder * (remainder + 1))
            throw new InvalidOperationException($"Incorrect checksum for {label}");
        Array.Sort(timings);
        double Percentile(double p) => timings[(int)Math.Ceiling(p * count) - 1] * 1e9 / Stopwatch.Frequency;
        Console.WriteLine($"{label,-30} {Percentile(.5),10:F0} {Percentile(.99),10:F0} {allocated,10:F1} {sum,14}");
    }
}
