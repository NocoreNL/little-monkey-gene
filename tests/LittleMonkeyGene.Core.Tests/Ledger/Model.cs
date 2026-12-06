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
/// A derived type of <see cref="SavingsAccount"/> without a set of its own in the API models of the tests, with a
/// concurrency token of its own, <c>Revision</c>, which the tokens of its base types leave out.
/// </summary>
public class PremiumSavingsAccount : SavingsAccount
{
    public decimal Bonus { get; set; }

    public int Revision { get; set; }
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

    public Account Account { get; set; } = null!;

    public decimal Amount { get; set; }
}

/// <summary>
/// A journal entry whose concurrency token is a <see cref="DateTime"/> the application sets, which the store keeps
/// without its <see cref="DateTimeKind"/>.
/// </summary>
public class Journal
{
    public int Id { get; set; }

    public string Text { get; set; } = string.Empty;

    public DateTime Stamp { get; set; }
}

public class Vault
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;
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

    public DbSet<Journal> Journals => Set<Journal>();

    public DbSet<Vault> Vaults => Set<Vault>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Account>(account =>
        {
            account.Property(a => a.Version).IsConcurrencyToken();
            account.OwnsOne(a => a.Address);
            account.HasMany(a => a.Postings).WithOne(p => p.Account).HasForeignKey(p => p.AccountId)
                .OnDelete(DeleteBehavior.Cascade);
            account.HasOne(a => a.Branch).WithMany(b => b.Accounts).HasForeignKey(a => a.BranchId)
                .OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<PremiumSavingsAccount>().Property(p => p.Revision).IsConcurrencyToken();
        modelBuilder.Entity<Posting>().Property<long>("Stamp").IsConcurrencyToken();
        modelBuilder.Entity<Journal>().Property(j => j.Stamp).IsConcurrencyToken();
        ConfigureVault(modelBuilder.Entity<Vault>());
        modelBuilder.Entity<LineItem>().HasKey(l => new { l.OrderNo, l.LineNo });
    }

    // EF caches the model once per context type, so this runs once per process: a test run uses one provider throughout (LMG_TEST_PROVIDER), which makes
    // the provider-specific shape safe without a custom model cache key.
    private void ConfigureVault(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Vault> vault)
    {
        switch (Database.ProviderName)
        {
            case "Microsoft.EntityFrameworkCore.SqlServer":
                vault.Property<byte[]>("RowVersion").IsRowVersion();
                break;
            case "Npgsql.EntityFrameworkCore.PostgreSQL":
                vault.Property<uint>("xmin").HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
                break;
            default:
                break;
        }
    }
}
