using LittleMonkeyGene.Core.Tests.Shop;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.Core.Tests.Ledger;

/// <summary>
/// A seeded ledger database on the provider the test run selects that lives as long as this object, its contexts sharing one connection: concurrency tokens (a CLR one on
/// accounts, a shadow one on postings, a DateTime one on journals), a composite key, an owned type, TPH inheritance two
/// levels deep, a cascading and a restricting relationship.
/// </summary>
public sealed class LedgerDb : IDisposable
{
    public static readonly Guid FirstVersion = new("00000000-0000-0000-0000-000000000001");

    public static readonly Guid SecondVersion = new("00000000-0000-0000-0000-000000000002");

    public static readonly Guid SaverVersion = new("00000000-0000-0000-0000-000000000003");

    public static readonly Guid PremiumVersion = new("00000000-0000-0000-0000-000000000004");

    public static readonly DateTime JournalStamp = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly Action<string>? _log;

    private LedgerDb(Action<string>? log)
    {
        _log = log;
        Database = TestDatabase.Create();
    }

    public TestDatabase Database { get; }

    public static LedgerDb CreateSeeded(Action<string>? log = null)
    {
        var db = new LedgerDb(log);
        using var context = db.NewContext(logged: false, retrying: false);
        context.Database.EnsureCreated();
        var main = new Branch { Id = 1, Name = "Main" };
        main.Accounts.Add(new Account
        {
            Id = 1,
            Name = "First",
            Balance = 100,
            Version = FirstVersion,
            Address = new Address { City = "Amsterdam" },
            Postings = [new Posting { Id = 1, Amount = 60 }, new Posting { Id = 2, Amount = 40 }],
        });
        main.Accounts.Add(new Account
        {
            Id = 2,
            Name = "Second",
            Balance = 25,
            Version = SecondVersion,
            Address = new Address { City = "Utrecht" },
            Postings = [new Posting { Id = 3, Amount = 25 }],
        });
        main.Accounts.Add(new SavingsAccount
        {
            Id = 3,
            Name = "Saver",
            Balance = 1000,
            Version = SaverVersion,
            Rate = 0.02m,
            Address = new Address { City = "Rotterdam" },
        });
        main.Accounts.Add(new PremiumSavingsAccount
        {
            Id = 4,
            Name = "Premium",
            Balance = 5000,
            Version = PremiumVersion,
            Rate = 0.03m,
            Bonus = 50,
            Revision = 1,
            Address = new Address { City = "Den Haag" },
        });
        context.Branches.Add(main);
        context.LineItems.AddRange(
            new LineItem { OrderNo = 1, LineNo = 1, Text = "1-1" },
            new LineItem { OrderNo = 1, LineNo = 2, Text = "1-2" },
            new LineItem { OrderNo = 2, LineNo = 1, Text = "2-1" });
        context.Journals.Add(new Journal { Id = 1, Text = "Opened", Stamp = JournalStamp });
        context.Vaults.Add(new Vault { Id = 1, Name = "Main" });
        foreach (var posting in context.ChangeTracker.Entries<Posting>())
        {
            posting.Property("Stamp").CurrentValue = posting.Entity.Id * 100L;
        }

        context.SaveChanges();
        db.Database.ResetKeySequences(context);
        return db;
    }

    public LedgerContext NewContext(bool retrying = false) => NewContext(logged: true, retrying);

    public void Dispose() => Database.Dispose();

    private LedgerContext NewContext(bool logged, bool retrying)
    {
        var options = Database.Use(
            new DbContextOptionsBuilder<LedgerContext>(),
            sharedConnection: true,
            executionStrategy: retrying ? dependencies => new RetryOnTransientTestException(dependencies) : null);
        if (logged && _log is not null)
        {
            options.LogTo(_log, [Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.CommandExecuted]);
        }

        return new LedgerContext(options.Options);
    }
}
