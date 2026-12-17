using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Xunit;

namespace ZoneTree.Sql.EFCore.Specifications.Integrity;

public sealed class StoreGenerated(StoreGenerated.Store fixture) : StoreGeneratedTestBase<StoreGenerated.Store>(fixture)
{
    protected override void UseTransaction(DatabaseFacade facade, IDbContextTransaction transaction)
        => facade.UseTransaction(transaction.GetDbTransaction());

    [Fact]
    public void Returning_matches_generated_keys_defaults_and_computed_values_to_each_batched_entry()
    {
        using var context = CreateContext();
        using var transaction = context.Database.BeginTransaction();
        var lines = Enumerable.Range(1, 70).Select(i => new Line { Units = i }).ToArray();
        context.AddRange(lines);
        Assert.Equal(lines.Length, context.SaveChanges(acceptAllChangesOnSuccess: false));
        foreach (var line in lines)
        {
            var entry = context.Entry(line);
            Assert.Equal(EntityState.Added, entry.State);
            Assert.Equal(16, entry.Property(l => l.Id).CurrentValue.Length);
            Assert.Equal(3, entry.Property(l => l.Cost).CurrentValue);
            Assert.Equal(3 * line.Units, entry.Property(l => l.Total).CurrentValue);
        }

        context.ChangeTracker.AcceptAllChanges();
        Assert.Equal(lines.Length, lines.Select(l => Convert.ToHexString(l.Id)).Distinct().Count());
        lines[0].Cost = 8;
        lines[^1].Units++;
        Assert.Equal(2, context.SaveChanges());
        Assert.Equal(8, lines[0].Total);
        Assert.Equal((lines.Length + 1) * 3, lines[^1].Total);
        context.ChangeTracker.Clear();

        var stored = context.Set<Line>().AsNoTracking().ToDictionary(l => Convert.ToHexString(l.Id));
        foreach (var line in lines)
        {
            var row = stored[Convert.ToHexString(line.Id)];
            Assert.Equal(line.Units, row.Units);
            Assert.Equal(line.Cost, row.Cost);
            Assert.Equal(row.Units * row.Cost, row.Total);
        }
    }

    private sealed class Line
    {
        public byte[] Id { get; set; } = null!;
        public int Units { get; set; }
        public int Cost { get; set; }
        public int Total { get; set; }
    }

    public sealed class Store : StoreGeneratedFixtureBase
    {
        protected override string StoreName => nameof(StoreGenerated);
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;

        public override DbContextOptionsBuilder AddOptions(DbContextOptionsBuilder builder)
            => base.AddOptions(builder).ConfigureWarnings(w => w.Ignore(RelationalEventId.BoolWithDefaultWarning));

        protected override void OnModelCreating(ModelBuilder builder, DbContext context)
        {
            builder.Entity<Line>(b =>
            {
                b.Property(e => e.Id).HasDefaultValueSql("randomblob(16)");
                b.Property(e => e.Cost).HasDefaultValue(3);
                b.Property(e => e.Total).HasComputedColumnSql("Units * Cost", stored: true);
            });

            builder.Entity<Gumball>(b =>
            {
                b.Property(e => e.Identity).HasDefaultValue("Banana Joe");
                b.Property(e => e.IdentityReadOnlyBeforeSave).HasDefaultValue("Doughnut Sheriff");
                b.Property(e => e.IdentityReadOnlyAfterSave).HasDefaultValue("Anton");
                b.Property(e => e.AlwaysIdentity).HasDefaultValue("Banana Joe");
                b.Property(e => e.AlwaysIdentityReadOnlyBeforeSave).HasDefaultValue("Doughnut Sheriff");
                b.Property(e => e.AlwaysIdentityReadOnlyAfterSave).HasDefaultValue("Anton");
                b.Property(e => e.Computed).HasDefaultValue("Alan");
                b.Property(e => e.ComputedReadOnlyBeforeSave).HasDefaultValue("Carmen");
                b.Property(e => e.ComputedReadOnlyAfterSave).HasDefaultValue("Tina Rex");
                b.Property(e => e.AlwaysComputed).HasDefaultValue("Alan");
                b.Property(e => e.AlwaysComputedReadOnlyBeforeSave).HasDefaultValue("Carmen");
                b.Property(e => e.AlwaysComputedReadOnlyAfterSave).HasDefaultValue("Tina Rex");
            });

            // The upstream model tests every combination of before/after save
            // behavior for OnAdd, OnUpdate and OnAddOrUpdate properties.
            var anais = builder.Entity<Anais>();
            foreach (var property in anais.Metadata.GetProperties())
                if (property.Name.StartsWith("On", StringComparison.Ordinal))
                    anais.Property(property.Name).HasDefaultValue("Rabbit");

            builder.Entity<WithBackingFields>(b =>
            {
                b.Property(e => e.NullableAsNonNullable).HasComputedColumnSql("1");
                b.Property(e => e.NonNullableAsNullable).HasComputedColumnSql("1");
            });

            builder.Entity<WithNoBackingFields>(b =>
            {
                b.Property(e => e.TrueDefault).HasDefaultValue(true);
                b.Property(e => e.NonZeroDefault).HasDefaultValue(-1);
                b.Property(e => e.FalseDefault).HasDefaultValue(false);
                b.Property(e => e.ZeroDefault).HasDefaultValue(0);
            });

            builder.Entity<WithNullableBackingFields>(b =>
            {
                b.Property(e => e.NullableBackedBoolTrueDefault).HasDefaultValue(true);
                b.Property(e => e.NullableBackedIntNonZeroDefault).HasDefaultValue(-1);
                b.Property(e => e.NullableBackedBoolFalseDefault).HasDefaultValue(false);
                b.Property(e => e.NullableBackedIntZeroDefault).HasDefaultValue(0);
            });

            builder.Entity<WithObjectBackingFields>(b =>
            {
                b.Property(e => e.NullableBackedBoolTrueDefault).HasDefaultValue(true);
                b.Property(e => e.NullableBackedIntNonZeroDefault).HasDefaultValue(-1);
                b.Property(e => e.NullableBackedBoolFalseDefault).HasDefaultValue(false);
                b.Property(e => e.NullableBackedIntZeroDefault).HasDefaultValue(0);
            });

            builder.Entity<NonStoreGenDependent>().Property(e => e.HasTemp).HasDefaultValue(777);
            base.OnModelCreating(builder, context);
        }
    }
}
