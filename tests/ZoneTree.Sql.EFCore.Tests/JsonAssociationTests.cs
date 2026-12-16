using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace ZoneTree.Sql.EFCore.Tests;

public partial class ProviderTests
{
    private sealed class Record
    {
        public int Id { get; set; }
        public Payload Data { get; set; } = new();
    }

    private sealed class Payload
    {
        public int Count { get; set; }
        public string? Label { get; set; }
        public bool Active { get; set; }
        public List<int> Numbers { get; set; } = [];
        public string? Sibling { get; set; } = "unchanged";
    }

    private sealed class JsonContext(DbContextOptions<JsonContext> options) : DbContext(options)
    {
        public DbSet<Record> Records => Set<Record>();

        protected override void OnModelCreating(ModelBuilder builder)
            => builder.Entity<Record>().ComplexProperty(e => e.Data, data =>
            {
                data.ToJson();
                data.Property(e => e.Label).HasJsonPropertyName("a.'[0]\"key");
            });
    }

    private async Task<JsonContext> CreateJsonContext()
    {
        var builder = new DbContextOptionsBuilder<JsonContext>();
        if (server) builder.UseZoneTreeSqlServer(_connection, o => o.UseNativeQueries(native));
        else builder.UseZoneTreeSql(_connection, o => o.UseNativeQueries(native));
        var context = new JsonContext(builder.Options);
        await context.Database.ExecuteSqlRawAsync(context.Database.GenerateCreateScript());
        context.AddRange(
            new Record { Id = 1, Data = new() { Count = 5, Numbers = [4, 8], Label = "old" } },
            new Record { Id = 2, Data = new() { Count = 9, Numbers = [6] } });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        return context;
    }

    [Test]
    public async Task JsonSettersPreserveTypesSiblingsAndOtherRows()
    {
        await using var context = await CreateJsonContext();
        var rows = context.Records.Where(e => e.Id == 1);
        var label = "O'Brien \"雪\"";
        var index = 1;
        var count = await rows.ExecuteUpdateAsync(s => s
            .SetProperty(e => e.Data.Count, e => e.Data.Count + 2)
            .SetProperty(e => e.Data.Active, e => true)
            .SetProperty(e => e.Data.Label, label)
            .SetProperty(e => e.Data.Numbers[index], 27));
        Assert.That(count, Is.EqualTo(1));
        var data = (await rows.AsNoTracking().SingleAsync()).Data;
        Assert.That(data.Count, Is.EqualTo(7));
        Assert.That(data.Label, Is.EqualTo(label));
        Assert.That(data.Active, Is.True);
        Assert.That(data.Numbers, Is.EqualTo(new[] { 4, 27 }));
        Assert.That(data.Sibling, Is.EqualTo("unchanged"));
        Assert.That(await rows.Select(e => e.Data.Label).SingleAsync(), Is.EqualTo(label));
        Assert.That(await context.Records.Where(e => e.Id == 2).Select(e => e.Data.Count).SingleAsync(), Is.EqualTo(9));

        rows.ExecuteUpdate(s => s.SetProperty(e => e.Data.Label, (string?)null));
        var json = context.Database.SqlQueryRaw<string>("SELECT Data AS Value FROM Records WHERE Id=1").Single();
        using var document = JsonDocument.Parse(json);
        Assert.That(document.RootElement.GetProperty("a.'[0]\"key").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That(document.RootElement.GetProperty("Active").ValueKind, Is.EqualTo(JsonValueKind.True));
    }

    [Test]
    public async Task FilteredJsonCollectionsKeepParentsAndDuplicateValues()
    {
        await using var context = await CreateJsonContext();
        List<int> numbers = [8, 8, 4];
        await context.Records.Where(e => e.Id == 1).ExecuteUpdateAsync(s =>
            s.SetProperty(e => e.Data.Numbers, numbers));
        var rows = await context.Records.OrderBy(r => r.Id)
            .Select(r => r.Data.Numbers.Where(n => n > 6).ToList()).ToListAsync();
        Assert.That(rows, Has.Count.EqualTo(2));
        Assert.That(rows[0], Is.EqualTo(new[] { 8, 8 }));
        Assert.That(rows[1], Is.Empty);
        var flat = await context.Records.SelectMany(r => r.Data.Numbers.Where(n => n > 6),
            (r, n) => new { r.Id, Number = n }).ToArrayAsync();
        Assert.That(flat, Has.Length.EqualTo(2));
        Assert.That(flat.All(x => x.Id == 1 && x.Number == 8), Is.True);
    }

    [Test]
    public async Task MissingAndNullJsonMembersInFiltersAndProjections()
    {
        await using var context = await CreateJsonContext();
        await context.Database.ExecuteSqlRawAsync("UPDATE Records SET Data=json_remove(Data, '$.Sibling') WHERE Id=2");
        await context.Database.ExecuteSqlRawAsync("UPDATE Records SET Data=json_set(Data, '$.Sibling', NULL) WHERE Id=1");
        var values = await context.Records.OrderBy(r => r.Id).Select(r => (string?)r.Data.Sibling).ToListAsync();
        Assert.That(values, Is.EqualTo(new string?[] { null, null }));
        Assert.That(await context.Records.CountAsync(r => r.Data.Sibling == null), Is.EqualTo(2));
    }

    [Test]
    public async Task WrongJsonMemberTypeReleasesReader()
    {
        await using var context = await CreateJsonContext();
        var rows = context.Records.OrderBy(e => e.Id).AsNoTracking();
        await rows.ToListAsync();
        await context.Database.ExecuteSqlRawAsync("UPDATE Records SET Data=json_set(Data, '$.Count', 'wrong') WHERE Id=2");
        Assert.Throws<InvalidOperationException>(() => rows.ToList());
        Assert.ThrowsAsync<InvalidOperationException>(() => rows.ToListAsync());
        Assert.That(context.ChangeTracker.Entries(), Is.Empty);
        await context.Database.ExecuteSqlRawAsync("UPDATE Records SET Data=json_set(Data, '$.Count', 11) WHERE Id=2");
        Assert.That((await rows.ToListAsync()).Select(e => e.Data.Count), Is.EqualTo(new[] { 5, 11 }));
    }
}
