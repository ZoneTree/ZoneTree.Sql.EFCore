using System.Net;
using ZoneTree.Sql.Server;
#if LOCAL_MAPPER
using ZoneTree.Sql.Mapper;
#endif
using System.Data.Common;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ZoneTree.Sql;
using ZoneTree.Sql.Client;

var iterations = args.Length > 0 ? int.Parse(args[0]) : 20_000;
ArgumentOutOfRangeException.ThrowIfNegativeOrZero(iterations);
Console.WriteLine($"Runtime {Environment.Version}, {iterations:N0} lookups, warmed up, one open connection");
Console.WriteLine($"{"Workload",-34} {"ns/op",12} {"p50 ns",10} {"p99 ns",10} {"B/op",10} {"checksum",12}");
using var sqlite = new SqliteConnection("Data Source=:memory:");
sqlite.Open();
using (var context = new Catalog(new DbContextOptionsBuilder<Catalog>().UseSqlite(sqlite).Options))
{
    Seed(context);
    Measure("SQLite EF", context);
    Writes("SQLite EF", context);
}

using var local = new ZoneTreeSqlConnection("Data Source=:memory:");
local.Open();
foreach (var native in new[] { false, true })
{
    using var context = new Catalog(new DbContextOptionsBuilder<Catalog>()
        .UseZoneTreeSql(local, o => o.UseNativeQueries(native)).Options);
    if (!native) Seed(context);
    Measure(native ? "ZoneTree EF native" : "ZoneTree EF driver", context);
    if (native) Writes("ZoneTree EF", context);
}

const string sql = "SELECT Score FROM Items WHERE Id = @id";
MeasureDriver(local, "ZoneTree ADO.NET");
using (var statement = local.NativeSession.Prepare(sql))
{
    Run("ZoneTree native", iterations, i =>
    {
        statement.Reset();
        statement.Bind(1, i);
        return statement.Step() ? statement.GetInt32(0) : throw new InvalidOperationException();
    });
}

#if LOCAL_MAPPER
Run("ZoneTree mapper", iterations, i => local.NativeSession.QuerySingle<int>("SELECT Score FROM Items WHERE Id = ?1", i));
#endif

if (args.Contains("--server"))
{
    using var store = ZoneTreeSqlDatabase.OpenInMemory();
    var config = new ZoneTreeSqlServerOptions();
    config.EndPoints.Add(new IPEndPoint(IPAddress.Loopback, 0));
    config.Databases["main"] = store;
    await using var server = await ZoneTreeSqlServer.StartAsync(config);
    var port = ((IPEndPoint)server.LocalEndPoints[0]).Port;
    await MeasureServer($"Server=127.0.0.1;Port={port};Database=main;Pooling=false");
}

if (Environment.GetEnvironmentVariable("ZONETREE_BENCHMARK_DATABASE") is { } connectionString)
    await MeasureServer(connectionString);

if (Environment.GetEnvironmentVariable("POSTGRES_BENCHMARK_DATABASE") is { } postgres)
{
    await using var context = new Catalog(new DbContextOptionsBuilder<Catalog>().UseNpgsql(postgres).Options);
    await context.Database.OpenConnectionAsync();
    Seed(context);
    Measure("PostgreSQL EF", context);
    Writes("PostgreSQL EF", context);
}

async Task MeasureServer(string connectionString)
{
    await using var remote = new ZoneTreeSqlClientConnection(connectionString);
    await remote.OpenAsync();
    foreach (var native in new[] { false, true })
    {
        await using var context = new Catalog(new DbContextOptionsBuilder<Catalog>()
            .UseZoneTreeSqlServer(remote, o => o.UseNativeQueries(native)).Options);
        if (!native) Seed(context);
        Measure(native ? "Server EF native" : "Server EF driver", context);
        if (native) Writes("Server EF", context);
    }
    MeasureDriver(remote, "Server ADO.NET");
#if LOCAL_MAPPER
    Run("Server mapper", iterations, i => remote.NativeSession.QuerySingle<int>("SELECT Score FROM Items WHERE Id = ?1", i));
#endif
    await using var statement = remote.NativeSession.Prepare(sql);
    Run("Server native", iterations, i =>
    {
        statement.ResetAsync().AsTask().GetAwaiter().GetResult();
        statement.Bind(1, i);
        return statement.Step() ? statement.GetInt32(0) : throw new InvalidOperationException();
    });
}

void Measure(string label, Catalog db)
{
    var lookup = EF.CompileQuery((Catalog db, int id) =>
        db.Items.AsNoTracking().Where(p => p.Id == id).Select(p => p.Score).Single());
    var range = EF.CompileQuery((Catalog db, int start) => db.Items.AsNoTracking()
        .Where(p => p.Id >= start).OrderBy(p => p.Id).Take(50).Select(p => p.Score));
    Run(label + " compiled", iterations, i => lookup(db, i));
    Run(label + " tracked", Math.Max(1, iterations / 10), i =>
    {
        db.ChangeTracker.Clear();
        return db.Items.Single(p => p.Id == i).Score;
    });
    int[] ids = [1, 25, 50, 100, 1024];
    Run(label + " contains", Math.Max(1, iterations / 10), _ =>
        db.Items.Where(p => ids.Contains(p.Id)).Sum(p => p.Score));
    Run(label + " range x50", Math.Max(1, iterations / 10), i => range(db, i).Sum());
}

void Writes(string label, Catalog db)
{
    var next = 1050;
    foreach (var size in new[] { 1, 10, 100, 1000 })
    {
        Run(label + " insert x" + size, Math.Clamp(iterations / (size * 100), 3, 100), _ =>
        {
            db.ChangeTracker.Clear();
            for (int j = 0; j < size; j++) db.Add(new Item { Id = ++next, Score = 2 * next });
            return db.SaveChanges();
        });
    }
    if (args.Contains("--generated"))
    {
        foreach (var size in new[] { 10, 100, 1000 })
        {
            Run(label + " generated x" + size, Math.Clamp(iterations / (size * 10), 10, 100), _ =>
            {
                db.ChangeTracker.Clear();
                var rows = new GeneratedItem[size];
                for (int j = 0; j < size; j++)
                    db.Add(rows[j] = new GeneratedItem { Score = j });
                var saved = db.SaveChanges();
                if (saved != size || rows.Any(row => row.Id == 0))
                    throw new InvalidOperationException("The generated keys were not propagated.");
                return saved;
            });
        }
    }
    db.ChangeTracker.Clear();
}

void MeasureDriver(DbConnection connection, string label)
{
    using var command = connection.CreateCommand();
    command.CommandText = sql;
    var id = command.CreateParameter();
    id.ParameterName = "@id";
    command.Parameters.Add(id);
    command.Prepare();
    Run(label, iterations, i =>
    {
        id.Value = i;
        using var reader = command.ExecuteReader();
        return reader.Read() ? reader.GetInt32(0) : throw new InvalidOperationException();
    });
}

static void Seed(Catalog context)
{
    if (!context.Database.EnsureCreated())
        throw new InvalidOperationException("Use an empty, disposable database for this benchmark.");
    context.AddRange(Enumerable.Range(1, 1050).Select(i => new Item { Id = i, Score = i * 2 }));
    context.SaveChanges();
    context.ChangeTracker.Clear();
}

static void Run(string label, int count, Func<int, int> read)
{
    for (int i = 0; i < Math.Min(count, 2000); i++) read(1 + i % 1000);
    long sum = 0;
    var timings = new long[count];
    var allocated = GC.GetAllocatedBytesForCurrentThread();
    var start = Stopwatch.GetTimestamp();
    for (int i = 0; i < count; ++i)
    {
        var before = Stopwatch.GetTimestamp();
        sum += read(1 + i % 1000);
        timings[i] = Stopwatch.GetTimestamp() - before;
    }
    var ns = Stopwatch.GetElapsedTime(start).TotalNanoseconds / count;
    var bytes = (GC.GetAllocatedBytesForCurrentThread() - allocated) / (double)count;
    Array.Sort(timings);
    double Percentile(double p) => timings[(int)Math.Ceiling(count * p) - 1] * 1e9 / Stopwatch.Frequency;
    Console.WriteLine($"{label,-34} {ns,12:F0} {Percentile(.50),10:F0} {Percentile(.99),10:F0} {bytes,10:F1} {sum,12}");
}

sealed class Catalog(DbContextOptions<Catalog> options) : DbContext(options)
{
    public DbSet<Item> Items => Set<Item>();
    public DbSet<GeneratedItem> GeneratedItems => Set<GeneratedItem>();
}

sealed class Item
{
    public int Id { get; set; }
    public int Score { get; set; }
}

sealed class GeneratedItem
{
    public int Id { get; set; }
    public int Score { get; set; }
}
