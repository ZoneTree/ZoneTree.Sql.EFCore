using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Xunit;

namespace ZoneTree.Sql.EFCore.Specifications.Integrity;

public sealed class NullKeys(NullKeys.Store fixture) : NullKeysTestBase<NullKeys.Store>(fixture)
{
    public sealed class Store : NullKeysFixtureBase
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
    }
}

public sealed class CompositeKeys(CompositeKeys.Store fixture) : CompositeKeyEndToEndTestBase<CompositeKeys.Store>(fixture)
{
    [Fact]
    public void Generated_key_components_propagate_to_dependents_and_partial_null_keys_stay_unmatched()
    {
        using var context = CreateContext();
        using var transaction = context.Database.BeginTransaction();
        var first = new Unicorn { Id2 = "shared", Name = "First" };
        var second = new Unicorn { Id2 = "shared", Name = "Second" };
        var link = new Link { Id = 1, Principal = second };
        context.AddRange(first, second, link);
        context.SaveChanges();

        Assert.Equal(1, first.Id1);
        Assert.Equal(1, second.Id1);
        Assert.NotEqual(Guid.Empty, second.Id3);
        Assert.NotEqual(first.Id3, second.Id3);
        Assert.Equal(second.Id1, link.Id1);
        Assert.Equal(second.Id2, link.Id2);
        Assert.Equal(second.Id3, link.Id3);

        context.AddRange(
            new Link { Id = 2, Id2 = second.Id2, Id3 = second.Id3 },
            new Link { Id = 3, Id1 = second.Id1, Id3 = second.Id3 },
            new Link { Id = 4, Id1 = second.Id1, Id2 = second.Id2 });
        context.SaveChanges();
        context.ChangeTracker.Clear();

        var links = context.Set<Link>().Include(l => l.Principal).OrderBy(l => l.Id).ToList();
        Assert.Equal(4, links.Count);
        Assert.Equal("Second", links[0].Principal!.Name);
        Assert.All(links.Skip(1), l => Assert.Null(l.Principal));
        Assert.Single(context.ChangeTracker.Entries<Unicorn>());
        links[1].Id1 = second.Id1;
        context.SaveChanges();
        Assert.Same(links[0].Principal, links[1].Principal);
        Assert.Equal(2, context.Set<Link>().Count(l => l.Principal != null));
    }

    [Fact]
    public void A_duplicate_composite_key_rolls_back_the_batch_without_changing_the_original()
    {
        using var context = CreateContext();
        using var transaction = context.Database.BeginTransaction();
        context.Add(new EarthPony { Id1 = 2, Id2 = 9, Name = "Original" });
        context.SaveChanges();
        context.ChangeTracker.Clear();

        context.AddRange(
            new EarthPony { Id1 = 1, Id2 = 9, Name = "New" },
            new EarthPony { Id1 = 2, Id2 = 9, Name = "Duplicate" });
        var error = Assert.Throws<DbUpdateException>(() => context.SaveChanges());
        Assert.Equal(ZoneTreeSqlErrorCode.Constraint, Assert.IsType<ZoneTreeSqlException>(error.GetBaseException()).Code);
        context.ChangeTracker.Clear();
        Assert.Equal("Original", context.EarthPonies.Single().Name);
    }

    private sealed class Link
    {
        public int Id { get; set; }
        public int? Id1 { get; set; }
        public string? Id2 { get; set; }
        public Guid? Id3 { get; set; }
        public Unicorn? Principal { get; set; }
    }

    public sealed class Store : CompositeKeyEndToEndFixtureBase
    {
        protected override ITestStoreFactory TestStoreFactory => StoreFactory.Instance;
        protected override Type ContextType => typeof(CompositeContext);
    }

    private sealed class CompositeContext(DbContextOptions options) : BronieContext(options)
    {
        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);
            // Only a single-column integer primary key gets an implicit identity.
            // Use a store default for the partition and a generated GUID for uniqueness.
            builder.Entity<Unicorn>().Property(e => e.Id1).HasDefaultValue(1);
            builder.Entity<Link>().HasOne(l => l.Principal).WithMany().HasForeignKey(l => new { l.Id1, l.Id2, l.Id3 });
        }
    }
}
