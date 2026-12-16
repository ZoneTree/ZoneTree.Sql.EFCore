using System.Data.Common;
using System.Net;
using Microsoft.EntityFrameworkCore;
using ZoneTree.Sql.Client;
using ZoneTree.Sql.Server;

namespace ZoneTree.Sql.EFCore.LookupBenchmarks;

internal static partial class Program
{
    private const string Lookup = "SELECT Score FROM Items WHERE Id = @id";

    [ZoneTreeLookup<Item>(nameof(Item.Score))]
    private static partial int GetScore(Catalog db, int id);

    private static async Task Main(string[] args)
    {
        var count = Benchmark.Start(args);
        using (var local = new ZoneTreeSqlConnection("Data Source=:memory:"))
        {
            local.Open();
            MeasureZoneTree(local, "Embedded", count);
            using var statement = local.NativeSession.Prepare(Lookup);
            Benchmark.Run("Embedded raw", count, id =>
            {
                statement.Reset();
                statement.Bind(1, id);
                return statement.Step() ? statement.GetInt32(0) : throw new InvalidOperationException();
            });
        }

        await MeasureServer(count);
    }

    private static async Task MeasureServer(int count)
    {
        using var store = ZoneTreeSqlDatabase.OpenInMemory();
        var config = new ZoneTreeSqlServerOptions();
        config.EndPoints.Add(new IPEndPoint(IPAddress.Loopback, 0));
        config.Databases["main"] = store;
        await using var server = await ZoneTreeSqlServer.StartAsync(config);
        var port = ((IPEndPoint)server.LocalEndPoints[0]).Port;
        using var remote = new ZoneTreeSqlClientConnection($"Server=127.0.0.1;Port={port};Database=main;Pooling=false");
        remote.Open();
        MeasureZoneTree(remote, "Loopback", count);
        await using var statement = remote.NativeSession.Prepare(Lookup);
        Benchmark.Run("Loopback raw", count, id =>
        {
            statement.ResetAsync().AsTask().GetAwaiter().GetResult();
            statement.Bind(1, id);
            return statement.Step() ? statement.GetInt32(0) : throw new InvalidOperationException();
        });
    }

    private static void MeasureZoneTree(DbConnection connection, string label, int count)
    {
        Benchmark.Seed(connection);
        foreach (var native in new[] { false, true })
        {
            var builder = new DbContextOptionsBuilder<Catalog>();
            if (connection is ZoneTreeSqlClientConnection remote)
                builder.UseZoneTreeSqlServer(remote, o => o.UseNativeQueries(native));
            else
                builder.UseZoneTreeSql((ZoneTreeSqlConnection)connection, o => o.UseNativeQueries(native));
            Benchmark.Measure($"{label} EF native={native}", count, builder.Options);
            if (native)
            {
                using var db = new Catalog(builder.Options);
                Benchmark.Run($"{label} typed", count, id => GetScore(db, id));
            }
        }
    }
}

public sealed partial class Catalog
{
    protected override void OnConfiguring(DbContextOptionsBuilder builder)
    {
        if (!builder.IsConfigured) builder.UseZoneTreeSql("Data Source=:memory:");
    }
}
