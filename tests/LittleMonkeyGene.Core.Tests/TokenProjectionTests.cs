using System.Linq.Expressions;
using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Ledger;
using LittleMonkeyGene.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

/// <summary>
/// The concurrency tokens a projection reads beside each entity it builds, at the root and at any depth below it,
/// and attaches to that entity in <see cref="TokenTable"/>.
/// </summary>
public sealed class TokenProjectionTests : IDisposable
{
    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity([new Claim("sub", "user")], "test"));

    private static readonly ConcurrencyToken First = ConcurrencyToken.From([LedgerDb.FirstVersion]);

    private readonly LedgerDb _ledger = LedgerDb.CreateSeeded();
    private readonly List<ServiceProvider> _providers = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        foreach (var provider in _providers)
        {
            provider.Dispose();
        }

        _ledger.Dispose();
    }

    [Fact]
    public async Task Root_level_tokens_are_attached()
    {
        var caller = Caller();

        var accounts = (await caller.Query<Account>().OrderBy(a => a.Id).Project(Accounts(readsTokens: true)).ToListAsync(Ct)).Value;
        var versioned = (await caller.Query<Account>().OrderBy(a => a.Id).WithConcurrencyTokens().ToListAsync(Ct)).Value;

        accounts.Select(a => a.Id).Should().Equal(1, 2, 3, 4);
        accounts.Select(TokenTable.Find).Should().Equal(versioned.Select(v => v.Token));
    }

    [Fact]
    public async Task Shadow_tokens_are_attached()
    {
        var caller = Caller();

        var postings = (await caller.Query<Posting>().OrderBy(p => p.Id).Project(Postings(readsTokens: true)).ToListAsync(Ct)).Value;
        var versioned = (await caller.Query<Posting>().OrderBy(p => p.Id).WithConcurrencyTokens().ToListAsync(Ct)).Value;

        postings.Select(p => p.Id).Should().Equal(1, 2, 3);
        postings.Select(TokenTable.Find).Should().Equal(versioned.Select(v => v.Token));
    }

    [Fact]
    public async Task Nested_collection_tokens_are_attached()
    {
        var selection = Accounts(readsTokens: false, new NavigationSelection("Postings", Postings(readsTokens: true)));

        var accounts = (await Caller().Query<Account>().OrderBy(a => a.Id).Project(selection).ToListAsync(Ct)).Value;

        accounts.SelectMany(a => a.Postings).Select(p => p.Id).Order().Should().Equal(1, 2, 3);
        ShouldCarryPostingTokens(accounts.SelectMany(a => a.Postings));
        accounts.Should().AllSatisfy(a => TokenTable.Find(a).Should().BeNull());
    }

    [Fact]
    public async Task Nested_collection_tokens_with_a_collection_limit()
    {
        var selection = Accounts(readsTokens: false, new NavigationSelection("Postings", Postings(readsTokens: true)));

        var accounts = (await Caller().Query<Account>().OrderBy(a => a.Id).Project(selection, collectionLimit: 1).ToListAsync(Ct)).Value;

        accounts.SelectMany(a => a.Postings).Select(p => p.Id).Should().Equal(1, 3);
        ShouldCarryPostingTokens(accounts.SelectMany(a => a.Postings));
        accounts.Should().AllSatisfy(a => TokenTable.Find(a).Should().BeNull());
    }

    [Fact]
    public async Task Nested_reference_tokens_are_attached()
    {
        var selection = Postings(readsTokens: false, new NavigationSelection("Account", Accounts(readsTokens: true)));

        var postings = (await Caller(a => a.Filter<HideSecondAccount>()).Query<Posting>().OrderBy(p => p.Id).Project(selection).ToListAsync(Ct)).Value;

        postings.Select(p => p.Id).Should().Equal(1, 2, 3);
        postings[0].Account.Id.Should().Be(1);
        TokenTable.Find(postings[0].Account).Should().Be(First);
        TokenTable.Find(postings[1].Account).Should().Be(First);
        postings[2].Account.Should().BeNull();
        postings.Should().AllSatisfy(p => TokenTable.Find(p).Should().BeNull());
    }

    [Fact]
    public async Task First_or_default_attaches()
    {
        var account = (await Caller().Query<Account>().Where(a => a.Id == 1).Project(Accounts(readsTokens: true)).FirstOrDefaultAsync(Ct)).Value;

        account!.Id.Should().Be(1);
        TokenTable.Find(account).Should().Be(First);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    public async Task Tokens_on_a_level_that_holds_a_collection(int? collectionLimit)
    {
        var caller = Caller();
        var selection = Accounts(readsTokens: true, new NavigationSelection("Postings", Postings(readsTokens: true)));

        var accounts = (await caller.Query<Account>().OrderBy(a => a.Id).Project(selection, collectionLimit).ToListAsync(Ct)).Value;
        var versioned = (await caller.Query<Account>().OrderBy(a => a.Id).WithConcurrencyTokens().ToListAsync(Ct)).Value;

        accounts.Select(TokenTable.Find).Should().Equal(versioned.Select(v => v.Token));
        accounts[0].Postings.Select(p => p.Id).Should().Equal(collectionLimit is null ? [1, 2] : [1]);
        accounts[1].Postings.Select(p => p.Id).Should().Equal(3);
        ShouldCarryPostingTokens(accounts.SelectMany(a => a.Postings));
    }

    [Fact]
    public async Task Reference_inside_a_collection_asks()
    {
        var selection = Accounts(
            readsTokens: false,
            new NavigationSelection("Postings", Postings(readsTokens: false, new NavigationSelection("Account", Accounts(readsTokens: true)))));

        var account = (await Caller().Query<Account>().Where(a => a.Id == 1).Project(selection).ToListAsync(Ct)).Value.Should().ContainSingle().Subject;

        TokenTable.Find(account).Should().BeNull();
        account.Postings.Should().HaveCount(2).And.AllSatisfy(p =>
        {
            TokenTable.Find(p).Should().BeNull();
            p.Account.Id.Should().Be(1);
            TokenTable.Find(p.Account).Should().Be(First);
        });
    }

    [Fact]
    public async Task Asking_for_tokens_of_a_type_without_any_throws()
    {
        var selection = new EntitySelection(
            Create(() => new LineItem()),
            [M((LineItem l) => l.OrderNo), M((LineItem l) => l.LineNo)],
            [],
            readsTokens: true);

        var read = () => Caller().Query<LineItem>().Project(selection).ToListAsync(Ct);

        await read.Should().ThrowAsync<InvalidOperationException>().WithMessage("LineItem has no concurrency token, so there is none to read.");
    }

    [Fact]
    public async Task Attach_is_safe_in_parallel()
    {
        var shared = new object();
        var sharedValues = new TokenValues(7L, null);
        var expectedShared = ConcurrencyToken.From([7L]);

        var results = await Task.WhenAll(Enumerable.Range(0, 32).Select(i => Task.Run(
            () =>
            {
                var correct = true;
                for (var round = 0; round < 200; round++)
                {
                    var own = new object();
                    TokenTable.Attach(own, new TokenValues((long)i, new TokenValues(round, null))).Should().BeSameAs(own);
                    TokenTable.Attach(shared, sharedValues);
                    correct &= ConcurrencyToken.From([(long)i, round]).Equals(TokenTable.Find(own));
                    correct &= expectedShared.Equals(TokenTable.Find(shared));
                    correct &= TokenTable.Find(new object()) is null;
                }

                return correct;
            },
            Ct)));

        results.Should().AllBeEquivalentTo(true);
    }

    private static void ShouldCarryPostingTokens(IEnumerable<Posting> postings)
        => postings.Should().AllSatisfy(p => TokenTable.Find(p).Should().Be(ConcurrencyToken.From([p.Id * 100L])));

    private static Expression<Func<T, TValue>> M<T, TValue>(Expression<Func<T, TValue>> member) => member;

    private static NewExpression Create<T>(Expression<Func<T>> create) => (NewExpression)create.Body;

    private static EntitySelection Accounts(bool readsTokens, params NavigationSelection[] navigations)
        => new(Create(() => new Account()), [M((Account a) => a.Id), M((Account a) => a.Name)], navigations, readsTokens);

    private static EntitySelection Postings(bool readsTokens, params NavigationSelection[] navigations)
        => new(Create(() => new Posting()), [M((Posting p) => p.Id), M((Posting p) => p.Amount)], navigations, readsTokens);

    private ApiCaller<LedgerContext> Caller(Action<EntityBuilder<Account>>? account = null)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => _ledger.NewContext());
        services.AddScoped<HideSecondAccount>();
        services.AddTestModel<LedgerContext>(b => b
            .Entity<Account>("Accounts", account ?? (_ => { }))
            .Entity<Posting>("Postings", _ => { })
            .Entity<LineItem>("LineItems", _ => { })
            .Collection<Account, Posting>("Postings", a => a.Postings)
            .Reference<Posting, Account>("Account", p => p.Account));
        services.AddInProcessApi<LedgerContext>();
        var provider = services.BuildServiceProvider();
        _providers.Add(provider);
        return provider.GetRequiredService<IApi<LedgerContext>>().For(User);
    }

    private sealed class HideSecondAccount : IFilter<Account>
    {
        public Expression<Func<Account, bool>> Filter(ReadContext context) => a => a.Id != 2;
    }
}
