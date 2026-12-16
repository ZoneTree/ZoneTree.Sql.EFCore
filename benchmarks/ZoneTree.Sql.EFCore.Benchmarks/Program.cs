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

var workerOption = args.SingleOrDefault(a => a.StartsWith("--concurrency=", StringComparison.Ordinal));
if (args.Contains("--persistent") || workerOption != null)
{
    var workers = workerOption == null ? 1 : int.Parse(workerOption.Split('=')[1]);
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workers);
    var persistent = args.Contains("--persistent");
    var directory = Directory.CreateTempSubdirectory("zonetree-benchmark-");
    try
    {
        var path = Path.Combine(directory.FullName, "local");
        var settings = persistent ? $"Data Source={path};Pooling=false" :
            $"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        await using var shared = new ZoneTreeSqlConnection(settings);
        await shared.OpenAsync();
        await ConcurrentLookups("embedded", workers, persistent,
            new DbContextOptionsBuilder<Catalog>().UseZoneTreeSql(settings).Options);
        if (args.Contains("--server"))
        {
            using var store = persistent ? ZoneTreeSqlDatabase.Open(Path.Combine(directory.FullName, "remote"))
                : ZoneTreeSqlDatabase.OpenInMemory();
            var config = new ZoneTreeSqlServerOptions();
            config.EndPoints.Add(new IPEndPoint(IPAddress.Loopback, 0));
            config.Databases["main"] = store;
            await using var server = await ZoneTreeSqlServer.StartAsync(config);
            var port = ((IPEndPoint)server.LocalEndPoints[0]).Port;
            var remoteSettings = $"Server=127.0.0.1;Port={port};Database=main;Max Sessions={workers}";
            try
            {
                await ConcurrentLookups("loopback", workers, persistent,
                    new DbContextOptionsBuilder<Catalog>().UseZoneTreeSqlServer(remoteSettings).Options);
            }
            finally
            {
                using var connection = new ZoneTreeSqlClientConnection(remoteSettings);
                ZoneTreeSqlClientConnection.ClearPool(connection);
            }
        }
    }
    finally { directory.Delete(recursive: true); }
}

async Task ConcurrentLookups(string label, int workers, bool persistent, DbContextOptions<Catalog> options)
{
    using (var setup = new Catalog(options)) Seed(setup);
    var lookup = EF.CompileQuery((Catalog db, int id) => db.Items.Where(p => p.Id == id).Select(p => p.Score).Single());
    var times = new long[checked(workers * iterations)];
    using var start = new Barrier(workers);
    var tasks = Enumerable.Range(0, workers).Select(worker => Task.Factory.StartNew(() =>
    {
        using var db = new Catalog(options);
        db.Database.OpenConnection();
        for (int i = 0; i < 100; ++i) lookup(db, i + 1);
        if (!start.SignalAndWait(TimeSpan.FromSeconds(30))) throw new TimeoutException("Worker warm-up timed out.");
        var begin = Stopwatch.GetTimestamp();
        long sum = 0;
        for (var i = 0; i < iterations; ++i)
        {
            var id = 1 + (i + worker * 17) % 1000;
            var before = Stopwatch.GetTimestamp();
            var score = lookup(db, id);
            times[worker * iterations + i] = Stopwatch.GetTimestamp() - before;
            if (score != 2 * id) throw new InvalidOperationException($"Unexpected score for {id}.");
            sum += score;
        }
        return (begin, end: Stopwatch.GetTimestamp(), sum);
    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
    var runs = await Task.WhenAll(tasks);
    var elapsed = Stopwatch.GetElapsedTime(runs.Min(r => r.begin), runs.Max(r => r.end));
    Array.Sort(times);
    double Percentile(double p) => times[(int)Math.Ceiling(p * times.Length) - 1] * 1e9 / Stopwatch.Frequency;
    Console.WriteLine($"{label} {(persistent ? "disk" : "memory")} {workers} workers, " +
        $"{times.Length / elapsed.TotalSeconds:N0} lookups/s, p50 {Percentile(.5):F0} ns, " +
        $"p99 {Percentile(.99):F0} ns, checksum {runs.Sum(r => r.sum)}");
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
    if (args.Contains("--mixed"))
    {
        Run(label + " mixed x11", Math.Clamp(iterations / 100, 5, 100), _ =>
        {
            db.ChangeTracker.Clear();
            for (int i = 1; i <= 10; ++i)
                db.Update(new Item { Id = i, Score = 2 * i });
            var added = new GeneratedItem { Score = 1 };
            db.Add(added);
            int saved = db.SaveChanges();
            if (saved != 11 || added.Id == 0) throw new InvalidOperationException("Incomplete mixed batch.");
            return saved;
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
