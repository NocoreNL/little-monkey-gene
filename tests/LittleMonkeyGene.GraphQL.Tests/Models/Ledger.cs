using System.Linq.Expressions;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.GraphQL.Tests.Models;

/// <summary>
/// An account; its concurrency token <c>Version</c> is a property GraphQL exposes, as is <c>Note</c>. Tests of hidden
/// properties hide its <c>InternalNote</c>.
/// </summary>
public class Account
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string? Note { get; set; }

    public int Balance { get; set; }

    public Guid Version { get; set; }

    public int? BranchId { get; set; }

    public string? InternalNote { get; set; }

    public List<Posting> Postings { get; set; } = [];
}

/// <summary>
/// A savings account, stored in the accounts' table, with a set of its own: a write through the accounts' set is
/// refused for it.
/// </summary>
public class SavingsAccount : Account
{
    public int Rate { get; set; }
}

/// <summary>
/// A branch; its accounts refer to it, and the database refuses to delete a branch that still has accounts.
/// </summary>
public class Branch
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public List<Account> Accounts { get; set; } = [];
}

/// <summary>
/// A posting; its concurrency token <c>Stamp</c> is a shadow property, which no descriptor can read.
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
/// A memo, without a concurrency token; the database sets <c>Touched</c> on every update, and <c>Priority</c> to a
/// default of 3 on an insert that gives none.
/// </summary>
public class Memo
{
    public int Id { get; set; }

    public string Text { get; set; } = string.Empty;

    public DateTimeOffset Touched { get; set; }

    public int Priority { get; set; }
}

public class LedgerContext(DbContextOptions<LedgerContext> options) : DbContext(options)
{
    public DbSet<Account> Accounts => Set<Account>();

    public DbSet<Posting> Postings => Set<Posting>();

    public DbSet<LineItem> LineItems => Set<LineItem>();

    public DbSet<Memo> Memos => Set<Memo>();

    public DbSet<SavingsAccount> SavingsAccounts => Set<SavingsAccount>();

    public DbSet<Branch> Branches => Set<Branch>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Account>(account =>
        {
            account.Property(a => a.Version).IsConcurrencyToken();
            account.HasMany(a => a.Postings).WithOne(p => p.Account).HasForeignKey(p => p.AccountId);
        });
        modelBuilder.Entity<Branch>()
            .HasMany(b => b.Accounts).WithOne().HasForeignKey(a => a.BranchId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<Posting>().Property<long>("Stamp").IsConcurrencyToken();
        modelBuilder.Entity<Memo>(memo =>
        {
            // The one alternate key of the GraphQL tests: no test changes a memo's text, and the inserts give each
            // memo a text of its own.
            memo.HasAlternateKey(m => m.Text);
            memo.Property(m => m.Touched).ValueGeneratedOnUpdate();
            memo.Property(m => m.Priority).HasDefaultValue(3);
        });
        modelBuilder.Entity<LineItem>().HasKey(nameof(LineItem.OrderNo), nameof(LineItem.LineNo));

        // Branch carries the database-generated token because, of the entities that are updatable, it is the one the other
        // tests do not assert to be tokenless (Memo is).
        DatabaseTokens.Configure(modelBuilder.Entity<Branch>(), Database.ProviderName);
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
/// The descriptors the GraphQL adapter would build from the entity table of <see cref="LedgerContext"/>.
/// </summary>
internal static class LedgerGraphQL
{
    public static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        new EntitySetEntry<Account>(
            "Accounts",
            () => new Account(),
            () => new Account(),
            [
                new PropertyEntry<Account, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Account, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
                new PropertyEntry<Account, string?>("Note", e => e.Note, e => e.Note, (e, v) => e.Note = v),
                new PropertyEntry<Account, int>("Balance", e => e.Balance, e => e.Balance, (e, v) => e.Balance = v),
                new PropertyEntry<Account, Guid>("Version", e => e.Version, e => e.Version, (e, v) => e.Version = v),
                new PropertyEntry<Account, int?>("BranchId", e => e.BranchId, e => e.BranchId, (e, v) => e.BranchId = v),
                new PropertyEntry<Account, string?>("InternalNote", e => e.InternalNote, e => e.InternalNote, (e, v) => e.InternalNote = v),
            ],
            [new CollectionEntry<Account, Posting>("Postings", e => e.Postings, e => e.Postings)]),
        new EntitySetEntry<Posting>(
            "Postings",
            () => new Posting(),
            () => new Posting(),
            [
                new PropertyEntry<Posting, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Posting, int>("AccountId", e => e.AccountId, e => e.AccountId, (e, v) => e.AccountId = v),
                new PropertyEntry<Posting, int>("Amount", e => e.Amount, e => e.Amount, (e, v) => e.Amount = v),
            ],
            [new ReferenceEntry<Posting, Account>("Account", e => e.Account, e => e.Account)]),
        new EntitySetEntry<LineItem>(
            "LineItems",
            () => new LineItem(),
            () => new LineItem(),
            [
                new PropertyEntry<LineItem, int>("OrderNo", e => e.OrderNo, e => e.OrderNo, (e, v) => e.OrderNo = v),
                new PropertyEntry<LineItem, int>("LineNo", e => e.LineNo, e => e.LineNo, (e, v) => e.LineNo = v),
                new PropertyEntry<LineItem, string>("Text", e => e.Text, e => e.Text, (e, v) => e.Text = v),
            ],
            []),
        new EntitySetEntry<Memo>(
            "Memos",
            () => new Memo(),
            () => new Memo(),
            [
                new PropertyEntry<Memo, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Memo, string>("Text", e => e.Text, e => e.Text, (e, v) => e.Text = v),
                new PropertyEntry<Memo, DateTimeOffset>("Touched", e => e.Touched, e => e.Touched, (e, v) => e.Touched = v),
                new PropertyEntry<Memo, int>("Priority", e => e.Priority, e => e.Priority, (e, v) => e.Priority = v),
            ],
            []),
        new EntitySetEntry<SavingsAccount>(
            "SavingsAccounts",
            () => new SavingsAccount(),
            () => new SavingsAccount(),
            [
                new PropertyEntry<SavingsAccount, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<SavingsAccount, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
                new PropertyEntry<SavingsAccount, string?>("Note", e => e.Note, e => e.Note, (e, v) => e.Note = v),
                new PropertyEntry<SavingsAccount, int>("Balance", e => e.Balance, e => e.Balance, (e, v) => e.Balance = v),
                new PropertyEntry<SavingsAccount, Guid>("Version", e => e.Version, e => e.Version, (e, v) => e.Version = v),
                new PropertyEntry<SavingsAccount, int?>("BranchId", e => e.BranchId, e => e.BranchId, (e, v) => e.BranchId = v),
                new PropertyEntry<SavingsAccount, string?>("InternalNote", e => e.InternalNote, e => e.InternalNote, (e, v) => e.InternalNote = v),
                new PropertyEntry<SavingsAccount, int>("Rate", e => e.Rate, e => e.Rate, (e, v) => e.Rate = v),
            ],
            [new CollectionEntry<SavingsAccount, Posting>("Postings", e => e.Postings, e => e.Postings)]),
        new EntitySetEntry<Branch>(
            "Branches",
            () => new Branch(),
            () => new Branch(),
            [
                new PropertyEntry<Branch, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Branch, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
            ],
            [new CollectionEntry<Branch, Account>("Accounts", e => e.Accounts, e => e.Accounts)]),
    ];

    public static IReadOnlyList<EntitySet> Sets { get; } = EntitySets.Build(Entries, GraphQLProtocol.Instance);

    /// <summary>
    /// Gets <see cref="Sets"/> with a <c>Balance</c> descriptor that has no setter, as the generator gives a property
    /// whose setter is not public: an output field no input writes, which a projection still sets.
    /// </summary>
    public static IReadOnlyList<EntitySetEntry> WithReadOnlyBalanceEntries { get; } =
    [
        new EntitySetEntry<Account>(
            "Accounts",
            () => new Account(),
            () => new Account(),
            [
                new PropertyEntry<Account, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Account, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
                new PropertyEntry<Account, string?>("Note", e => e.Note, e => e.Note, (e, v) => e.Note = v),
                new PropertyEntry<Account, int>("Balance", e => e.Balance, e => e.Balance, null),
                new PropertyEntry<Account, Guid>("Version", e => e.Version, e => e.Version, (e, v) => e.Version = v),
                new PropertyEntry<Account, int?>("BranchId", e => e.BranchId, e => e.BranchId, (e, v) => e.BranchId = v),
                new PropertyEntry<Account, string?>("InternalNote", e => e.InternalNote, e => e.InternalNote, (e, v) => e.InternalNote = v),
            ],
            [new CollectionEntry<Account, Posting>("Postings", e => e.Postings, e => e.Postings)]),
        .. Entries.Skip(1),
    ];

    public static IReadOnlyList<EntitySet> WithReadOnlyBalance { get; } = EntitySets.Build(WithReadOnlyBalanceEntries, GraphQLProtocol.Instance);
}

/// <summary>
/// Seeds the ledger.
/// </summary>
internal static class LedgerSeed
{
    public static readonly Guid FirstVersion = new("11111111-1111-1111-1111-111111111111");

    public static void Add(LedgerContext context)
    {
        context.Branches.Add(new Branch { Id = 1, Name = "Main" });
        var first = new Account { Id = 1, Name = "First", Note = "n", InternalNote = "Q7X9-01", Version = FirstVersion, Balance = 10, BranchId = 1 };
        var hidden = new Account { Id = 2, Name = "Hidden", InternalNote = "Q7X9-02", Version = Guid.NewGuid() };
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
