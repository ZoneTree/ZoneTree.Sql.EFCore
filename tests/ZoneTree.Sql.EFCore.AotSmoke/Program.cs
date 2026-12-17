using System.Diagnostics.CodeAnalysis;
using System.Net;
using ZoneTree.Sql.Server;
using Microsoft.EntityFrameworkCore;

namespace ZoneTree.Sql.EFCore.AotSmoke;

internal static class Program
{
    private static async Task Main()
    {
        await Check(null);
        using var store = ZoneTreeSqlDatabase.OpenInMemory();
        var options = new ZoneTreeSqlServerOptions();
        options.EndPoints.Add(new IPEndPoint(IPAddress.Loopback, 0));
        options.Databases["main"] = store;
        await using var server = await ZoneTreeSqlServer.StartAsync(options);
        var port = ((IPEndPoint)server.LocalEndPoints[0]).Port;
        await Check($"Server=127.0.0.1;Port={port};Database=main;Pooling=false");
        Console.WriteLine("AOT smoke passed for embedded and server");
    }

    private static async Task Check(string? settings)
    {
        foreach (var native in new[] { true, false })
        {
            using var db = new SmokeContext(settings, native);
            db.Database.ExecuteSqlRaw("CREATE TABLE Items (Id INTEGER PRIMARY KEY, Name TEXT NOT NULL)");
            db.AddRange(new Item { Name = "native" }, new Item { Name = "second" });
            db.SaveChanges();
            db.ChangeTracker.Clear();
            for (var id = 1; id <= 2; id++)
            {
                var name = db.Items.Where(x => x.Id == id).Select(x => x.Name).Single();
                var asyncName = await db.Items.Where(x => x.Id == id).Select(x => x.Name).SingleAsync();
                if (name != (id == 1 ? "native" : "second") || asyncName != name)
                    throw new InvalidOperationException("Incorrect scalar projection.");
            }
            var absent = 99;
            if (await db.Items.Where(x => x.Id == absent).Select(x => x.Id).SingleOrDefaultAsync() != 0)
                throw new InvalidOperationException("Missing key returned a value.");
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            try
            {
#if NET10_0
                // EF 10's generated SingleOrDefaultAsync interceptor drops the token.
                // Pass it to the async enumerator instead.
                var sequence = db.Items.Where(x => x.Id == absent).Select(x => x.Id).AsAsyncEnumerable();
                _ = await sequence.SingleOrDefaultAsync(cancel.Token);
#else
                _ = await db.Items.Where(x => x.Id == absent).Select(x => x.Id).SingleOrDefaultAsync(cancel.Token);
#endif
                throw new Exception("Pre-cancelled read accepted.");
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            var min = 0;
            var rows = db.Items.Where(x => x.Id > min).OrderBy(x => x.Id).Select(x => x.Name).ToArray();
            if (rows.Length != 2 || rows[1] != "second") throw new InvalidOperationException("Incorrect range.");
            try
            {
                _ = db.Items.Where(x => x.Id > min).Select(x => x.Id).Single();
                throw new Exception("Multiple matches accepted.");
            }
            catch (InvalidOperationException) { }
            var existing = 2;
            if (db.Items.Where(x => x.Id == existing).Select(x => x.Id).Single() != existing)
                throw new InvalidOperationException("Failed to reuse reader.");
            db.Database.ExecuteSqlRaw("DROP TABLE Items");
        }
    }
}

public sealed class SmokeContext : DbContext
{
    private readonly string? _server;
    private readonly bool _native = true;
    // EF Core marks every DbContext constructor as not fully trim and AOT safe.
    // This app precompiles its queries, and CI runs the published binary to prove them.
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = DbContextJustification)]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = DbContextJustification)]
    public SmokeContext() { }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = DbContextJustification)]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = DbContextJustification)]
    public SmokeContext(string? server, bool native) => (_server, _native) = (server, native);

    private const string DbContextJustification = "Queries are precompiled and verified in the published binary.";
    public DbSet<Item> Items => Set<Item>();
    protected override void OnConfiguring(DbContextOptionsBuilder builder)
    {
        if (_server == null) builder.UseZoneTreeSql("Data Source=:memory:", o => o.UseNativeQueries(_native));
        else builder.UseZoneTreeSqlServer(_server, o => o.UseNativeQueries(_native));
    }
}

public sealed class Item
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
}
