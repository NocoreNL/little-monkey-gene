using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.Core.Tests.Ledger;

public class Branch
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public List<Account> Accounts { get; set; } = [];
}

public class Account
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public decimal Balance { get; set; }

    public Guid Version { get; set; }

    public Address Address { get; set; } = new();

    public int BranchId { get; set; }

    public Branch Branch { get; set; } = null!;

    public List<Posting> Postings { get; set; } = [];
}

public class SavingsAccount : Account
{
    public decimal Rate { get; set; }
}

/// <summary>
/// A derived type of <see cref="SavingsAccount"/> without a set of its own in the API models of the tests.
/// </summary>
public class PremiumSavingsAccount : SavingsAccount
{
    public decimal Bonus { get; set; }
}

public class Address
{
    public string City { get; set; } = string.Empty;
}

/// <summary>
/// A posting; its concurrency token <c>Stamp</c> is a shadow property.
/// </summary>
public class Posting
{
    public int Id { get; set; }

    public int AccountId { get; set; }

    public decimal Amount { get; set; }
}

public class LineItem
{
    public int OrderNo { get; set; }

    public int LineNo { get; set; }

    public string Text { get; set; } = string.Empty;
}

public class LedgerContext(DbContextOptions<LedgerContext> options) : DbContext(options)
{
    public DbSet<Account> Accounts => Set<Account>();

    public DbSet<SavingsAccount> Savings => Set<SavingsAccount>();

    public DbSet<Posting> Postings => Set<Posting>();

    public DbSet<LineItem> LineItems => Set<LineItem>();

    public DbSet<Branch> Branches => Set<Branch>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Account>(account =>
        {
            account.Property(a => a.Version).IsConcurrencyToken();
            account.OwnsOne(a => a.Address);
            account.HasMany(a => a.Postings).WithOne().HasForeignKey(p => p.AccountId)
                .OnDelete(DeleteBehavior.Cascade);
            account.HasOne(a => a.Branch).WithMany(b => b.Accounts).HasForeignKey(a => a.BranchId)
                .OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<PremiumSavingsAccount>();
        modelBuilder.Entity<Posting>().Property<long>("Stamp").IsConcurrencyToken();
        modelBuilder.Entity<LineItem>().HasKey(l => new { l.OrderNo, l.LineNo });
    }
}
