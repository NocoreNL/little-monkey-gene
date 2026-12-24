using System.Linq.Expressions;
using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Ledger;
using LittleMonkeyGene.Core.Tests.Shop;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

public sealed class InProcessUpdateDeleteTests : IDisposable
{
    private const int Hammer = 1;
    private const int Drill = 3;

    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity([new Claim("sub", "user")], "test"));

    private static readonly ConcurrencyToken First = ConcurrencyToken.From([LedgerDb.FirstVersion]);

    private readonly ShopDb _shop = ShopDb.CreateSeeded();
    private readonly LedgerDb _ledger = LedgerDb.CreateSeeded();
    private readonly ServiceProvider _shopProvider;
    private readonly ServiceProvider _ledgerProvider;

    public InProcessUpdateDeleteTests()
    {
        var shop = new ServiceCollection();
        shop.AddScoped(_ => _shop.NewContext());
        shop.AddScoped<MutableTenant>();
        shop.AddScoped<ICurrentTenant>(sp => sp.GetRequiredService<MutableTenant>());
        shop.AddScoped<TenantFilter>();
        shop.AddScoped<ShopTenantContext>();
        shop.AddSingleton(new ApiModelBuilder()
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", p => p.BaseFilter<ITenantOwned, TenantFilter>())
            .CallerContext<ShopTenant, ShopTenantContext>()
            .Build());
        shop.AddInProcessApi<ShopContext>();
        _shopProvider = shop.BuildServiceProvider();

        _ledgerProvider = LedgerServices(_ => { }).BuildServiceProvider();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _shopProvider.Dispose();
        _ledgerProvider.Dispose();
        _shop.Dispose();
        _ledger.Dispose();
    }

    [Fact]
    public async Task Update_through_the_caller()
    {
        var result = await Shop(1).UpdateAsync<Product>(Hammer, c => c.Set(p => p.Price, 11), cancellationToken: Ct);

        result.IsSuccess.Should().BeTrue();
        result.Value.Item.Price.Should().Be(11);
        result.Value.Token.Should().BeNull();
        (await StoredProduct(Hammer)).Price.Should().Be(11);
    }

    [Fact]
    public async Task Update_gives_the_token_and_refuses_a_stale_one()
    {
        var updated = await Ledger().UpdateAsync<Account>(1, c => c.Set(a => a.Name, "Renamed"), First, Ct);
        var stale = await Ledger().UpdateAsync<Account>(1, c => c.Set(a => a.Name, "Again"), ConcurrencyToken.From([Guid.Empty]), Ct);

        updated.Value.Token.Should().Be(First);
        stale.Problem!.Kind.Should().Be(ProblemKind.PreconditionFailed);
    }

    [Fact]
    public async Task Replace_through_the_caller()
    {
        var result = await Shop(1).ReplaceAsync(
            new Product { Id = Hammer, Name = "Mallet", Price = 12, TenantId = 1, CategoryId = 1 },
            cancellationToken: Ct);

        result.IsSuccess.Should().BeTrue();
        result.Value.Item.Name.Should().Be("Mallet");
        (await StoredProduct(Hammer)).Name.Should().Be("Mallet");
    }

    [Fact]
    public async Task Delete_through_the_caller()
    {
        var result = await Shop(1).DeleteAsync<Product>(Hammer, cancellationToken: Ct);

        result.IsSuccess.Should().BeTrue();
        result.Problem.Should().BeNull();
        await using var context = _shop.NewContext();
        (await context.Products.AnyAsync(p => p.Id == Hammer, Ct)).Should().BeFalse();
    }

    [Fact]
    public async Task Delete_of_a_missing_key_is_not_found()
    {
        var result = await Shop(1).DeleteAsync<Product>(42, cancellationToken: Ct);

        result.IsSuccess.Should().BeFalse();
        result.Problem.Should().Be(new Problem(ProblemKind.NotFound, "There is no Products with key 42."));
    }

    [Fact]
    public async Task Caller_context_classes_run_for_writes()
    {
        var hidden = await Shop(1).UpdateAsync<Product>(Drill, c => c.Set(p => p.Price, 31), cancellationToken: Ct);
        var visible = await Shop(2).UpdateAsync<Product>(Drill, c => c.Set(p => p.Price, 32), cancellationToken: Ct);

        hidden.Problem.Should().Be(new Problem(ProblemKind.NotFound, "There is no Products with key 3."));
        visible.IsSuccess.Should().BeTrue();
        (await StoredProduct(Drill)).Price.Should().Be(32);
    }

    [Fact]
    public async Task Write_of_an_unexposed_type_is_not_found()
    {
        var result = await Ledger().DeleteAsync<LineItem>(new object[] { 1, 1 }, cancellationToken: Ct);

        result.Problem!.Kind.Should().Be(ProblemKind.NotFound);
    }

    [Fact]
    public async Task Key_of_the_wrong_type_throws()
    {
        var update = () => Shop(1).UpdateAsync<Product>("1", c => c.Set(p => p.Price, 11), cancellationToken: Ct);

        await update.Should().ThrowAsync<ArgumentException>().WithParameterName("key");
    }

    [Fact]
    public async Task Reading_with_tokens_returns_shadow_tokens()
    {
        var result = await Ledger().Query<Posting>().OrderBy(p => p.Id).WithConcurrencyTokens().ToListAsync(Ct);

        result.Value.Select(v => v.Item.Id).Should().Equal(1, 2, 3);
        result.Value.Select(v => v.Token).Should().Equal(
            ConcurrencyToken.From([100L]),
            ConcurrencyToken.From([200L]),
            ConcurrencyToken.From([300L]));
    }

    [Fact]
    public async Task Shadow_token_survives_the_reset_of_a_hidden_property()
    {
        // The write resets the hidden amount and detaches the posting; the shadow stamp lives only in the entry, so the
        // token must be read before the detach.
        var services = new ServiceCollection();
        services.AddScoped(_ => _ledger.NewContext());
        services.AddScoped<RenewStamp>();
        services.AddSingleton(new ApiModelBuilder()
            .Entity<Account>("Accounts", _ => { })
            .Entity<Posting>("Postings", p => p.BeforeUpdate<RenewStamp>())
            .Configure(static r => new ApiConfiguration<LedgerContext>(r).Hide<Posting>(p => p.Amount))
            .Build());
        services.AddInProcessApi<LedgerContext>();
        await using var provider = services.BuildServiceProvider();
        var caller = provider.GetRequiredService<IApi<LedgerContext>>().For(User);

        var updated = await caller.UpdateAsync<Posting>(1, c => c.Set(p => p.AccountId, 1), ConcurrencyToken.From([100L]), Ct);

        updated.IsSuccess.Should().BeTrue();
        updated.Value.Item.Amount.Should().Be(0);
        updated.Value.Token.Should().Be(ConcurrencyToken.From([101L]));
        var read = await caller.Query<Posting>().Where(p => p.Id == 1).WithConcurrencyTokens().FirstOrDefaultAsync(Ct);
        read.Value!.Token.Should().Be(updated.Value.Token);
        await using var context = _ledger.NewContext();
        (await context.Postings.AsNoTracking().SingleAsync(p => p.Id == 1, Ct)).Amount.Should().Be(60);
    }

    [Fact]
    public async Task Reading_with_tokens_after_a_hop()
    {
        var result = await Ledger().Query<Account>().Where(a => a.Id == 1)
            .SelectMany(a => a.Postings).OrderBy(p => p.Id).WithConcurrencyTokens().ToListAsync(Ct);

        result.Value.Select(v => v.Item.Id).Should().Equal(1, 2);
        result.Value.Select(v => v.Token).Should().Equal(ConcurrencyToken.From([100L]), ConcurrencyToken.From([200L]));
    }

    [Fact]
    public async Task Reading_the_first_row_with_its_token()
    {
        var first = await Ledger().Query<Account>().WithConcurrencyTokens().FirstOrDefaultAsync(Ct);
        var none = await Ledger().Query<Account>().Where(a => a.Id == 42).WithConcurrencyTokens().FirstOrDefaultAsync(Ct);

        first.Value!.Item.Id.Should().Be(1);
        first.Value.Token.Should().Be(First);
        none.Value.Should().BeNull();
    }

    [Fact]
    public async Task Reading_with_tokens_after_a_projection()
    {
        // The projection leaves the token out of the entity; the token is read beside it, from the row.
        var selection = new EntitySelection(
            Create(() => new Account()),
            [M((Account a) => a.Id), M((Account a) => a.Name)],
            [new NavigationSelection("Postings", new EntitySelection(Create(() => new Posting()), [M((Posting p) => p.Id)], []))]);

        var result = await Ledger().Query<Account>().Where(a => a.Id == 1).Project(selection).WithConcurrencyTokens().ToListAsync(Ct);

        var row = result.Value.Should().ContainSingle().Subject;
        row.Item.Name.Should().Be("First");
        row.Item.Version.Should().Be(Guid.Empty);
        row.Item.Postings.Select(p => p.Id).Order().Should().Equal(1, 2);
        row.Token.Should().Be(First);
    }

    [Fact]
    public async Task Reading_with_tokens_of_a_type_without_tokens_throws_at_the_terminal_call()
    {
        var query = Shop(1).Query<Product>().WithConcurrencyTokens();

        await query.Invoking(q => q.ToListAsync(Ct)).Should().ThrowAsync<ArgumentException>().WithMessage("*Product*");
    }

    [Fact]
    public async Task Reading_with_tokens_keeps_filtered_rows_hidden()
    {
        await using var provider = LedgerServices(a => a.Filter<HideSecondAccount>()).BuildServiceProvider();

        var result = await provider.GetRequiredService<IApi<LedgerContext>>().For(User)
            .Query<Account>().OrderBy(a => a.Id).WithConcurrencyTokens().ToListAsync(Ct);

        result.Value.Select(v => v.Item.Id).Should().Equal(1, 3, 4);
        result.Value[0].Token.Should().Be(First);
    }

    [Fact]
    public async Task Tokens_of_a_derived_row_are_those_of_the_set_it_is_written_through()
    {
        // The premium account's own token, Revision, is not one of SavingsAccount's.
        var read = (await Ledger().Query<SavingsAccount>().Where(s => s.Id == 4).WithConcurrencyTokens().FirstOrDefaultAsync(Ct)).Value!;
        var held = Ledger().ConcurrencyTokenOf<SavingsAccount>(read.Item);

        var updated = await Ledger().UpdateAsync<SavingsAccount>(4, c => c.Set(s => s.Rate, 0.04m), read.Token, Ct);
        var reread = (await Ledger().Query<SavingsAccount>().Where(s => s.Id == 4).WithConcurrencyTokens().FirstOrDefaultAsync(Ct)).Value!;
        var deleted = await Ledger().DeleteAsync<SavingsAccount>(4, updated.Value.Token, Ct);

        held.Should().Be(read.Token);
        updated.Problem.Should().BeNull();
        updated.Value.Token.Should().Be(reread.Token);
        deleted.Problem.Should().BeNull();
    }

    [Fact]
    public async Task Hidden_row_with_a_stale_token_is_not_found()
    {
        await using var provider = LedgerServices(a => a.Filter<HideSecondAccount>()).BuildServiceProvider();
        var caller = provider.GetRequiredService<IApi<LedgerContext>>().For(User);
        var stale = ConcurrencyToken.From([Guid.Empty]);

        var updated = await caller.UpdateAsync<Account>(2, c => c.Set(a => a.Name, "Renamed"), stale, Ct);
        var deleted = await caller.DeleteAsync<Account>(2, stale, Ct);

        var notFound = new Problem(ProblemKind.NotFound, "There is no Accounts with key 2.");
        updated.Problem.Should().Be(notFound);
        deleted.Problem.Should().Be(notFound);
        (await StoredAccount(2)).Name.Should().Be("Second");
    }

    [Fact]
    public async Task Replace_with_a_stale_token_is_precondition_failed()
    {
        var result = await Ledger().ReplaceAsync(
            new Account { Id = 1, Name = "Replaced", BranchId = 1, Address = new Ledger.Address { City = "Amsterdam" } },
            ConcurrencyToken.From([Guid.Empty]),
            Ct);

        result.Problem!.Kind.Should().Be(ProblemKind.PreconditionFailed);
        (await StoredAccount(1)).Name.Should().Be("First");
    }

    [Fact]
    public async Task Delete_with_a_stale_token_is_precondition_failed()
    {
        var result = await Ledger().DeleteAsync<Account>(1, ConcurrencyToken.From([Guid.Empty]), Ct);

        result.Problem!.Kind.Should().Be(ProblemKind.PreconditionFailed);
        (await StoredAccount(1)).Name.Should().Be("First");
    }

    [Fact]
    public async Task Request_callers_share_the_model_read_for_tokens()
    {
        var created = 0;
        var services = LedgerServices(_ => { });
        services.AddScoped(_ =>
        {
            Interlocked.Increment(ref created);
            return _ledger.NewContext();
        });
        await using var provider = services.BuildServiceProvider();
        var model = provider.GetRequiredService<ApiModel>();
        await using var scope = provider.CreateAsyncScope();

        var ownedToken = provider.GetRequiredService<IApi<LedgerContext>>().For(User)
            .ConcurrencyTokenOf(new Account { Version = LedgerDb.FirstVersion });
        var requestToken = RequestCallers.Create<LedgerContext>(scope.ServiceProvider, model, User, [], null)
            .ConcurrencyTokenOf(new Account { Version = LedgerDb.FirstVersion });

        // One context read the model for both callers: the bootstrap's, which every runner of the context shares.
        ownedToken.Should().Be(First);
        requestToken.Should().Be(First);
        created.Should().Be(1);
        var bootstrap = provider.GetRequiredService<ContextBootstrap<LedgerContext>>();
        new OperationRunner<LedgerContext>(scope.ServiceProvider, model, null).EntityModel.Should().BeSameAs(bootstrap.EntityModel);
        created.Should().Be(1);
    }

    [Fact]
    public void ConcurrencyTokenOf_reads_a_clr_token()
        => Ledger().ConcurrencyTokenOf(new Account { Id = 1, Version = LedgerDb.FirstVersion }).Should().Be(First);

    [Fact]
    public void ConcurrencyTokenOf_refuses_a_shadow_token()
    {
        var read = () => Ledger().ConcurrencyTokenOf(new Posting { Id = 1 });

        read.Should().Throw<InvalidOperationException>().WithMessage("*Stamp*WithConcurrencyTokens*");
    }

    [Fact]
    public void ConcurrencyTokenOf_refuses_a_type_without_tokens()
    {
        var read = () => Shop(1).ConcurrencyTokenOf(new Product());

        read.Should().Throw<ArgumentException>().WithMessage("*Product*");
    }

    [Fact]
    public async Task Replace_of_a_derived_item_through_the_base_type_throws()
    {
        var replace = () => Ledger().ReplaceAsync<Account>(
            new SavingsAccount { Id = 3, Name = "Saver", BranchId = 1, Rate = 0.05m },
            cancellationToken: Ct);

        await replace.Should().ThrowAsync<ArgumentException>().WithParameterName("item").WithMessage("*SavingsAccount*replace*");
        await using var context = _ledger.NewContext();
        (await context.Savings.SingleAsync(s => s.Id == 3, Ct)).Rate.Should().Be(0.02m);
    }

    private static Expression<Func<T, TValue>> M<T, TValue>(Expression<Func<T, TValue>> member) => member;

    private static NewExpression Create<T>(Expression<Func<T>> create) => (NewExpression)create.Body;

    private ServiceCollection LedgerServices(Action<EntityBuilder<Account>> account)
    {
        var ledger = new ServiceCollection();
        ledger.AddScoped(_ => _ledger.NewContext());
        ledger.AddScoped<HideSecondAccount>();
        ledger.AddSingleton(new ApiModelBuilder()
            .Entity<Account>("Accounts", account)
            .Entity<SavingsAccount>("Savings", _ => { })
            .Entity<Posting>("Postings", _ => { })
            .Collection<Account, Posting>("Postings", a => a.Postings)
            .Build());
        ledger.AddInProcessApi<LedgerContext>();
        return ledger;
    }

    private async Task<Account> StoredAccount(int id)
    {
        await using var context = _ledger.NewContext();
        return await context.Accounts.AsNoTracking().SingleAsync(a => a.Id == id, Ct);
    }

    private ApiCaller<ShopContext> Shop(int tenant)
        => _shopProvider.GetRequiredService<IApi<ShopContext>>().For(User).With(new ShopTenant(tenant));

    private ApiCaller<LedgerContext> Ledger() => _ledgerProvider.GetRequiredService<IApi<LedgerContext>>().For(User);

    private async Task<Product> StoredProduct(int id)
    {
        await using var context = _shop.NewContext();
        return await context.Products.AsNoTracking().SingleAsync(p => p.Id == id, Ct);
    }

    private sealed record ShopTenant(int Id);

    private sealed class HideSecondAccount : IFilter<Account>
    {
        public Expression<Func<Account, bool>> Filter(ReadContext context) => a => a.Id != 2;
    }

    private sealed class RenewStamp : IBeforeUpdate<Posting>
    {
        public ValueTask<HookResult> BeforeUpdate(Posting item, WriteContext<Posting> context)
        {
            context.DbContext.Entry(item).Property<long>("Stamp").CurrentValue++;
            return HookResult.Continue;
        }
    }

    private sealed class MutableTenant : ICurrentTenant
    {
        public int Id { get; set; }
    }

    private sealed class ShopTenantContext(MutableTenant tenant) : ICallerContext<ShopTenant>
    {
        public ValueTask Apply(ShopTenant value, CancellationToken cancellationToken)
        {
            tenant.Id = value.Id;
            return ValueTask.CompletedTask;
        }
    }
}
