using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LittleMonkeyGene.OData.Tests.Models;

/// <summary>
/// A branch; its <c>Region</c> has no public setter, so OData exposes it as read-only, though it has a database default.
/// </summary>
public class Branch
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Region { get; private set; } = "North";

    public List<Account> Accounts { get; set; } = [];
}

/// <summary>
/// An account; its concurrency token <c>Version</c> is a property OData exposes, and <c>Note</c> is one the
/// descriptor table leaves out.
/// </summary>
public class Account
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string? Note { get; set; }

    public int? Limit { get; set; }

    public int Balance { get; set; }

    public Guid Version { get; set; }

    public int? BranchId { get; set; }

    public List<Posting> Postings { get; set; } = [];
}

/// <summary>
/// A posting; its concurrency token <c>Stamp</c> is a shadow property, which OData cannot name.
/// </summary>
public class Posting
{
    public int Id { get; set; }

    public int AccountId { get; set; }

    public int Amount { get; set; }

    public Account Account { get; set; } = null!;
}

/// <summary>
/// A line item with a composite key, declared in an order that is not alphabetical.
/// </summary>
public class LineItem
{
    public int OrderNo { get; set; }

    public int LineNo { get; set; }

    public string Text { get; set; } = string.Empty;
}

/// <summary>
/// A memo, without a concurrency token; the database sets its <c>Revision</c> on every insert and update, its
/// <c>Stamped</c> on every update only, and its <c>Priority</c> to a default of 3 on an insert that gives none.
/// </summary>
public class Memo
{
    public int Id { get; set; }

    public string Text { get; set; } = string.Empty;

    public int? Revision { get; set; }

    public DateTimeOffset? Stamped { get; set; }

    public int Priority { get; set; }
}

public class LedgerContext(DbContextOptions<LedgerContext> options) : DbContext(options)
{
    public DbSet<Account> Accounts => Set<Account>();

    public DbSet<Posting> Postings => Set<Posting>();

    public DbSet<LineItem> LineItems => Set<LineItem>();

    public DbSet<Memo> Memos => Set<Memo>();

    public DbSet<Branch> Branches => Set<Branch>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Account>(account =>
        {
            account.Property(a => a.Version).IsConcurrencyToken();
            account.HasMany(a => a.Postings).WithOne(p => p.Account).HasForeignKey(p => p.AccountId);
        });
        modelBuilder.Entity<Branch>().Property(b => b.Region).HasDefaultValue("North");
        modelBuilder.Entity<Branch>().HasMany(b => b.Accounts).WithOne().HasForeignKey(a => a.BranchId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<Posting>().Property<long>("Stamp").IsConcurrencyToken();
        modelBuilder.Entity<LineItem>().HasKey(nameof(LineItem.OrderNo), nameof(LineItem.LineNo));
        modelBuilder.Entity<Memo>(memo =>
        {
            memo.Property(m => m.Revision).ValueGeneratedOnAddOrUpdate();
            memo.Property(m => m.Stamped).ValueGeneratedOnUpdate();
            memo.Property(m => m.Priority).HasDefaultValue(3);
        });
        ConfigureBranchToken(modelBuilder.Entity<Branch>());
    }

    // EF caches the model once per context type, so this runs once per process: a test run uses one provider throughout (LMG_TEST_PROVIDER), which makes
    // the provider-specific shape safe without a custom model cache key. Branch carries the database-generated token because, of the entities that
    // are updatable, it is the one the other tests do not assert to be tokenless (Memo is).
    private void ConfigureBranchToken(EntityTypeBuilder<Branch> branch)
    {
        switch (Database.ProviderName)
        {
            case "Microsoft.EntityFrameworkCore.SqlServer":
                branch.Property<byte[]>("RowVersion").IsRowVersion();
                break;
            case "Npgsql.EntityFrameworkCore.PostgreSQL":
                branch.Property<uint>("xmin").HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
                break;
            default:
                break;
        }
    }
}

/// <summary>
/// Gives an account a new version on every update.
/// </summary>
public sealed class AccountVersionStamp : IBeforeUpdate<Account>
{
    public ValueTask<HookResult> BeforeUpdate(Account item, WriteContext<Account> context)
    {
        item.Version = Guid.NewGuid();
        return ValueTask.FromResult(HookResult.Continue);
    }
}

/// <summary>
/// Adds one to a posting's shadow <c>Stamp</c> on every update.
/// </summary>
public sealed class PostingStamp : IBeforeUpdate<Posting>
{
    public ValueTask<HookResult> BeforeUpdate(Posting item, WriteContext<Posting> context)
    {
        var stamp = context.DbContext.Entry(item).Property<long>("Stamp");
        stamp.CurrentValue += 1;
        return ValueTask.FromResult(HookResult.Continue);
    }
}

/// <summary>
/// Hides the account named <c>Hidden</c>.
/// </summary>
public sealed class HiddenAccountFilter : IFilter<Account>
{
    public Expression<Func<Account, bool>> Filter(ReadContext context) => a => a.Name != "Hidden";
}

/// <summary>
/// The descriptors <see cref="ODataDescriptorBuilder"/> would build from the entity table of
/// <see cref="LedgerContext"/>, except that <c>Account.Note</c> is left out, so that OData does not expose it.
/// </summary>
internal static class LedgerOData
{
    public static IReadOnlyList<ODataEntitySet> Sets { get; } =
    [
        new ODataEntitySet<Account>(
            "Accounts",
            () => new Account(),
            [
                new ODataProperty<Account, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new ODataProperty<Account, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
                new ODataProperty<Account, int?>("Limit", e => e.Limit, e => e.Limit, (e, v) => e.Limit = v),
                new ODataProperty<Account, int>("Balance", e => e.Balance, e => e.Balance, (e, v) => e.Balance = v),
                new ODataProperty<Account, Guid>("Version", e => e.Version, e => e.Version, (e, v) => e.Version = v),
                new ODataProperty<Account, int?>("BranchId", e => e.BranchId, e => e.BranchId, (e, v) => e.BranchId = v),
            ],
            [
                new ODataCollection<Account, Posting>("Postings", e => e.Postings),
            ]),
        new ODataEntitySet<Posting>(
            "Postings",
            () => new Posting(),
            [
                new ODataProperty<Posting, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new ODataProperty<Posting, int>("AccountId", e => e.AccountId, e => e.AccountId, (e, v) => e.AccountId = v),
                new ODataProperty<Posting, int>("Amount", e => e.Amount, e => e.Amount, (e, v) => e.Amount = v),
            ],
            [
                new ODataReference<Posting, Account>("Account", e => e.Account),
            ]),
        new ODataEntitySet<LineItem>(
            "LineItems",
            () => new LineItem(),
            [
                new ODataProperty<LineItem, int>("OrderNo", e => e.OrderNo, e => e.OrderNo, (e, v) => e.OrderNo = v),
                new ODataProperty<LineItem, int>("LineNo", e => e.LineNo, e => e.LineNo, (e, v) => e.LineNo = v),
                new ODataProperty<LineItem, string>("Text", e => e.Text, e => e.Text, (e, v) => e.Text = v),
            ],
            []),
        new ODataEntitySet<Memo>(
            "Memos",
            () => new Memo(),
            [
                new ODataProperty<Memo, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new ODataProperty<Memo, string>("Text", e => e.Text, e => e.Text, (e, v) => e.Text = v),
                new ODataProperty<Memo, int?>("Revision", e => e.Revision, e => e.Revision, (e, v) => e.Revision = v),
                new ODataProperty<Memo, DateTimeOffset?>("Stamped", e => e.Stamped, e => e.Stamped, (e, v) => e.Stamped = v),
                new ODataProperty<Memo, int>("Priority", e => e.Priority, e => e.Priority, (e, v) => e.Priority = v),
            ],
            []),
        new ODataEntitySet<Branch>(
            "Branches",
            () => new Branch(),
            [
                new ODataProperty<Branch, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new ODataProperty<Branch, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
                new ODataProperty<Branch, string>("Region", e => e.Region, e => e.Region, null),
            ],
            [
                new ODataCollection<Branch, Account>("Accounts", e => e.Accounts),
            ]),
    ];
}

/// <summary>
/// Seeds the ledger.
/// </summary>
internal static class LedgerSeed
{
    public static readonly Guid FirstVersion = new("11111111-1111-1111-1111-111111111111");

    public static void Add(LedgerContext context)
    {
        var main = new Branch { Id = 1, Name = "Main" };
        var first = new Account { Id = 1, Name = "First", Version = FirstVersion, Balance = 10, BranchId = 1 };
        var hidden = new Account { Id = 2, Name = "Hidden", Version = Guid.NewGuid() };
        context.Branches.Add(main);
        context.Accounts.AddRange(first, hidden);
        var one = new Posting { Id = 1, AccountId = 1, Amount = 5 };
        var two = new Posting { Id = 2, AccountId = 1, Amount = 7 };
        context.Postings.AddRange(one, two);
        context.Entry(one).Property("Stamp").CurrentValue = 1L;
        context.Entry(two).Property("Stamp").CurrentValue = 2L;
        context.LineItems.AddRange(
            new LineItem { OrderNo = 1, LineNo = 2, Text = "1-2" },
            new LineItem { OrderNo = 2, LineNo = 1, Text = "2-1" });
        context.Memos.Add(new Memo { Id = 1, Text = "hello" });
    }
}
