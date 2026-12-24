using System.Linq.Expressions;
using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Ledger;
using LittleMonkeyGene.Core.Tests.Shop;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

public sealed class ConcurrencyTests : IDisposable
{
    private const string Changed = "The entity was changed by someone else since it was read.";

    private static readonly ConcurrencyToken First = ConcurrencyToken.From([LedgerDb.FirstVersion]);
    private static readonly ConcurrencyToken Stale = ConcurrencyToken.From([Guid.Empty]);

    private readonly LedgerDb _ledger = LedgerDb.CreateSeeded();
    private readonly Recorder _recorder = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _ledger.Dispose();

    [Fact]
    public async Task Matching_token_updates()
    {
        var result = await Run(p => p.BeforeUpdate<RenewAccount>(), (b, s) => TestWrites.UpdateAsync(b, 1, Rename("Renamed"), First, s, null, Ct));

        result.Problem.Should().BeNull();
        result.Token.Should().NotBeNull().And.NotBe(First);
        (await StoredAccount(1)).Name.Should().Be("Renamed");
    }

    [Fact]
    public async Task Stale_token_is_precondition_failed_before_any_hook()
    {
        var result = await Run(p => p.BeforeUpdate<RenewAccount>(), (b, s) => TestWrites.UpdateAsync(b, 1, Rename("Renamed"), Stale, s, null, Ct));

        result.Problem.Should().Be(new Problem(ProblemKind.PreconditionFailed, Changed));
        result.Item.Should().BeNull();
        _recorder.Events.Should().BeEmpty();
        var stored = await StoredAccount(1);
        stored.Name.Should().Be("First");
        stored.Version.Should().Be(LedgerDb.FirstVersion);
    }

    [Fact]
    public async Task Matching_token_replaces()
    {
        var result = await Run(p => p.BeforeUpdate<RenewAccount>(), (b, s) => TestWrites.ReplaceAsync(b, Item("Replaced"), First, s, null, Ct));

        result.Problem.Should().BeNull();
        result.Token.Should().NotBeNull().And.NotBe(First);
        (await StoredAccount(1)).Name.Should().Be("Replaced");
    }

    [Fact]
    public async Task Stale_token_on_replace_is_precondition_failed_before_any_hook()
    {
        var result = await Run(p => p.BeforeUpdate<RenewAccount>(), (b, s) => TestWrites.ReplaceAsync(b, Item("Replaced"), Stale, s, null, Ct));

        result.Problem.Should().Be(new Problem(ProblemKind.PreconditionFailed, Changed));
        _recorder.Events.Should().BeEmpty();
        (await StoredAccount(1)).Name.Should().Be("First");
    }

    [Fact]
    public async Task Matching_token_deletes()
    {
        var result = await Run(p => p.BeforeDelete<RenewAccount>(), (b, s) => TestWrites.DeleteAsync(b, 1, First, s, null, Ct));

        result.Problem.Should().BeNull();
        result.Token.Should().BeNull();
        await using var context = _ledger.NewContext();
        (await context.Accounts.AnyAsync(a => a.Id == 1, Ct)).Should().BeFalse();
    }

    [Fact]
    public async Task Stale_token_on_delete_is_precondition_failed_before_any_hook()
    {
        var result = await Run(p => p.BeforeDelete<RenewAccount>(), (b, s) => TestWrites.DeleteAsync(b, 1, Stale, s, null, Ct));

        result.Problem.Should().Be(new Problem(ProblemKind.PreconditionFailed, Changed));
        _recorder.Events.Should().BeEmpty();
        await using var context = _ledger.NewContext();
        (await context.Accounts.AnyAsync(a => a.Id == 1, Ct)).Should().BeTrue();
    }

    [Fact]
    public async Task Shadow_token_is_checked()
    {
        var changes = new Changes<Posting>().Set(p => p.Amount, 61).List;

        var stale = await RunPosting((b, s) => TestWrites.UpdateAsync(b, 1, changes, ConcurrencyToken.From([99L]), s, null, Ct));
        var matching = await RunPosting((b, s) => TestWrites.UpdateAsync(b, 1, changes, ConcurrencyToken.From([100L]), s, null, Ct));

        stale.Problem.Should().Be(new Problem(ProblemKind.PreconditionFailed, Changed));
        _recorder.Events.Should().Equal(["before"]);
        matching.Problem.Should().BeNull();
        matching.Token.Should().Be(ConcurrencyToken.From([101L]));
        await using var context = _ledger.NewContext();
        var stored = await context.Postings.SingleAsync(p => p.Id == 1, Ct);
        stored.Amount.Should().Be(61);
        context.Entry(stored).Property<long>("Stamp").CurrentValue.Should().Be(101);
    }

    [Fact]
    public async Task Token_from_an_update_is_accepted_by_the_next()
    {
        var first = await Run(p => p.BeforeUpdate<RenewAccount>(), (b, s) => TestWrites.UpdateAsync(b, 1, Rename("Once"), First, s, null, Ct));
        var second = await Run(p => p.BeforeUpdate<RenewAccount>(), (b, s) => TestWrites.UpdateAsync(b, 1, Rename("Twice"), first.Token, s, null, Ct));

        first.Problem.Should().BeNull();
        second.Problem.Should().BeNull();
        second.Token.Should().NotBe(first.Token);
        var stored = await StoredAccount(1);
        stored.Name.Should().Be("Twice");
        second.Token.Should().Be(ConcurrencyToken.From([stored.Version]));
    }

    [Fact]
    public async Task Token_from_an_update_is_the_stored_one_when_the_store_changes_the_value()
    {
        var model = new ApiModelBuilder().Entity<Journal>("Journals", j => j.BeforeUpdate<StampJournal>()).Build();
        await using var reader = _ledger.NewContext();

        // The token a client read: the store may keep the stamp without its kind, so it is read back rather than assumed.
        var expected = ConcurrencyToken.From([(await reader.Journals.AsNoTracking().SingleAsync(j => j.Id == 1, Ct)).Stamp]);
        var changes = new Changes<Journal>().Set(j => j.Text, "Once").List;

        var first = await RunLedger(typeof(Journal), model, (b, s) => TestWrites.UpdateAsync(b, 1, changes, expected, s, null, Ct));
        var second = await RunLedger(typeof(Journal), model, (b, s) => TestWrites.UpdateAsync(b, 1, changes, first.Token, s, null, Ct));

        first.Problem.Should().BeNull();
        second.Problem.Should().BeNull();
        await using var context = _ledger.NewContext();
        var stored = await context.Journals.AsNoTracking().SingleAsync(j => j.Id == 1, Ct);
        second.Token.Should().Be(ConcurrencyToken.From([stored.Stamp]));
    }

    [Fact]
    public async Task Concurrent_change_between_load_and_save_is_precondition_failed_and_not_retried()
    {
        var model = new ApiModelBuilder().Entity<Account>("Accounts", p => p.BeforeUpdate<ConcurrentWriter>()).Build();

        // The context retries transient failures; a concurrency failure at save is not one.
        var result = await RunLedger(
            typeof(Account), model, (b, s) => TestWrites.UpdateAsync(b, 1, Rename("Renamed"), First, s, null, Ct), retrying: true);

        result.Problem.Should().Be(new Problem(ProblemKind.PreconditionFailed, Changed));
        _recorder.Events.Should().Equal(["concurrent"]);
        var stored = await StoredAccount(1);
        stored.Name.Should().Be("First");
    }

    [Fact]
    public async Task Soft_delete_checks_the_token()
    {
        var result = await Run(p => p.AroundDelete<SoftDeleteAccount>(), (b, s) => TestWrites.DeleteAsync(b, 1, Stale, s, null, Ct));

        result.Problem.Should().Be(new Problem(ProblemKind.PreconditionFailed, Changed));
        _recorder.Events.Should().BeEmpty();
        var stored = await StoredAccount(1);
        stored.Name.Should().Be("First");
    }

    [Fact]
    public async Task Base_soft_delete_checks_the_token()
    {
        var result = await Run(p => p.BaseAroundDelete<object, SoftDeleteAnything>(), (b, s) => TestWrites.DeleteAsync(b, 1, Stale, s, null, Ct));

        result.Problem.Should().Be(new Problem(ProblemKind.PreconditionFailed, Changed));
        _recorder.Events.Should().BeEmpty();
        (await StoredAccount(1)).Version.Should().Be(LedgerDb.FirstVersion);
    }

    [Fact]
    public async Task Base_soft_delete_with_a_matching_token_saves_and_keeps_the_row()
    {
        var result = await Run(
            p => p.BaseAroundDelete<object, SoftDeleteAnything>().BeforeDelete<RenewAccount>(),
            (b, s) => TestWrites.DeleteAsync(b, 1, First, s, null, Ct));

        result.Problem.Should().BeNull();
        _recorder.Events.Should().Equal(["before", "soft-delete:Account"]);
        (await StoredAccount(1)).Version.Should().NotBe(LedgerDb.FirstVersion);
    }

    [Fact]
    public async Task Token_on_a_type_without_tokens_throws()
    {
        using var shop = ShopDb.CreateSeeded();
        var model = new ApiModelBuilder()
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", _ => { })
            .Build();
        await using var provider = new ServiceCollection().BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await using var context = shop.NewContext();
        var operation = new OperationScope(scope.ServiceProvider, context, new ClaimsPrincipal());
        var changes = new Changes<Product>().Set(p => p.Price, 11).List;

        var act = () => TestWrites.UpdateAsync(model.FindEntity<Product>()!, 1, changes, First, operation, null, Ct);

        (await act.Should().ThrowAsync<ArgumentException>())
            .Which.Message.Should().StartWith("The entities of 'Products' have no concurrency token");
        await using var check = shop.NewContext();
        (await check.Products.SingleAsync(p => p.Id == 1, Ct)).Price.Should().Be(10);
    }

    [Fact(Skip = SkipReasons.NeedsDatabaseGeneratedToken, SkipUnless = nameof(TestProviders.IsServer), SkipType = typeof(TestProviders))]
    public async Task Database_token_is_read_and_changes_on_update()
    {
        await using var provider = VaultServices().BuildServiceProvider();
        var vaults = provider.GetRequiredService<IApi<LedgerContext>>().For(new ClaimsPrincipal());
        var read = (await vaults.Query<Vault>().WithConcurrencyTokens().FirstOrDefaultAsync(Ct)).Value!;

        var updated = await vaults.UpdateAsync<Vault>(1, c => c.Set(v => v.Name, "Renamed"), read.Token, Ct);

        read.Token.Should().NotBeNull();
        updated.Problem.Should().BeNull();
        updated.Value.Token.Should().NotBeNull().And.NotBe(read.Token);
    }

    [Fact(Skip = SkipReasons.NeedsDatabaseGeneratedToken, SkipUnless = nameof(TestProviders.IsServer), SkipType = typeof(TestProviders))]
    public async Task Stale_database_token_is_PreconditionFailed()
    {
        await using var provider = VaultServices().BuildServiceProvider();
        var vaults = provider.GetRequiredService<IApi<LedgerContext>>().For(new ClaimsPrincipal());
        var read = (await vaults.Query<Vault>().WithConcurrencyTokens().FirstOrDefaultAsync(Ct)).Value!;
        (await vaults.UpdateAsync<Vault>(1, c => c.Set(v => v.Name, "First"), read.Token, Ct)).Problem.Should().BeNull();

        var stale = await vaults.UpdateAsync<Vault>(1, c => c.Set(v => v.Name, "Second"), read.Token, Ct);

        stale.Problem.Should().Be(new Problem(ProblemKind.PreconditionFailed, Changed));
        await using var context = _ledger.NewContext();
        (await context.Vaults.AsNoTracking().SingleAsync(v => v.Id == 1, Ct)).Name.Should().Be("First");
    }

    [Fact(Skip = SkipReasons.NeedsDatabaseGeneratedToken, SkipUnless = nameof(TestProviders.IsServer), SkipType = typeof(TestProviders))]
    public async Task Database_token_is_read_inside_a_projection()
    {
        await using var provider = VaultServices().BuildServiceProvider();
        var vaults = provider.GetRequiredService<IApi<LedgerContext>>().For(new ClaimsPrincipal());

        // The projection leaves the token out of the entity; the token is read beside it, from the row. A shadow token is never on the entity itself.
        var selection = new EntitySelection(Create(() => new Vault()), [M((Vault v) => v.Id), M((Vault v) => v.Name)], []);

        var whole = (await vaults.Query<Vault>().WithConcurrencyTokens().FirstOrDefaultAsync(Ct)).Value!;
        var projected = (await vaults.Query<Vault>().Project(selection).WithConcurrencyTokens().ToListAsync(Ct)).Value.Should().ContainSingle().Subject;

        projected.Item.Name.Should().Be("Main");
        projected.Token.Should().NotBeNull().And.Be(whole.Token);
    }

    [Fact(Skip = SkipReasons.NeedsDatabaseGeneratedToken, SkipUnless = nameof(TestProviders.IsServer), SkipType = typeof(TestProviders))]
    public async Task Shadow_token_is_refused_by_ConcurrencyTokenOf()
    {
        await using var provider = VaultServices().BuildServiceProvider();
        var vaults = provider.GetRequiredService<IApi<LedgerContext>>().For(new ClaimsPrincipal());
        var read = (await vaults.Query<Vault>().WithConcurrencyTokens().FirstOrDefaultAsync(Ct)).Value!;

        // The entity does not carry its shadow token, so only a read with WithConcurrencyTokens gives it.
        var act = () => vaults.ConcurrencyTokenOf(read.Item);

        var shadow = TestProviders.IsSqlServer ? "RowVersion" : "xmin";
        act.Should().Throw<InvalidOperationException>()
            .WithMessage($"The concurrency token '{shadow}' of Vault is a shadow property, which the entity does not carry; read the entity with WithConcurrencyTokens to get its token.");
    }

    private static IReadOnlyList<PropertyChange> Rename(string name) => new Changes<Account>().Set(a => a.Name, name).List;

    private static Account Item(string name)
        => new() { Id = 1, Name = name, Balance = 100, BranchId = 1, Address = new Address { City = "Amsterdam" } };

    private static Expression<Func<T, TValue>> M<T, TValue>(Expression<Func<T, TValue>> member) => member;

    private static NewExpression Create<T>(Expression<Func<T>> create) => (NewExpression)create.Body;

    private async Task<Account> StoredAccount(int id)
    {
        await using var context = _ledger.NewContext();
        return await context.Accounts.AsNoTracking().SingleAsync(a => a.Id == id, Ct);
    }

    private ServiceCollection VaultServices()
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => _ledger.NewContext());
        services.AddSingleton(new ApiModelBuilder().Entity<Vault>("Vaults", _ => { }).Build());
        services.AddInProcessApi<LedgerContext>();
        return services;
    }

    private Task<WriteResult> Run(Action<EntityBuilder<Account>> configure, Func<EntityBinding, OperationScope, Task<WriteResult>> write)
        => RunLedger(typeof(Account), new ApiModelBuilder().Entity<Account>("Accounts", configure).Build(), write);

    private Task<WriteResult> RunPosting(Func<EntityBinding, OperationScope, Task<WriteResult>> write)
        => RunLedger(typeof(Posting), new ApiModelBuilder().Entity<Posting>("Postings", p => p.BeforeUpdate<RenewPosting>()).Build(), write);

    private async Task<WriteResult> RunLedger(
        Type type,
        ApiModel model,
        Func<EntityBinding, OperationScope, Task<WriteResult>> write,
        bool retrying = false)
    {
        var services = new ServiceCollection()
            .AddSingleton(_recorder)
            .AddSingleton(_ledger)
            .AddScoped<RenewAccount>()
            .AddScoped<RenewPosting>()
            .AddScoped<ConcurrentWriter>()
            .AddScoped<SoftDeleteAccount>()
            .AddScoped<SoftDeleteAnything>()
            .AddScoped<StampJournal>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await using var context = _ledger.NewContext(retrying);
        var operation = new OperationScope(scope.ServiceProvider, context, new ClaimsPrincipal());
        return await write(model.FindEntity(type)!, operation);
    }

    /// <summary>
    /// Renews the client-managed token of an account, as an application that manages its own tokens does.
    /// </summary>
    private sealed class RenewAccount(Recorder recorder) : IBeforeUpdate<Account>, IBeforeDelete<Account>
    {
        public ValueTask<HookResult> BeforeUpdate(Account item, WriteContext<Account> context) => Renew(item);

        public ValueTask<HookResult> BeforeDelete(Account item, WriteContext<Account> context) => Renew(item);

        private ValueTask<HookResult> Renew(Account item)
        {
            recorder.Events.Add("before");
            item.Version = Guid.NewGuid();
            return HookResult.Continue;
        }
    }

    /// <summary>
    /// Stamps a journal entry with the current time, in UTC, as its concurrency token.
    /// </summary>
    private sealed class StampJournal : IBeforeUpdate<Journal>
    {
        public ValueTask<HookResult> BeforeUpdate(Journal item, WriteContext<Journal> context)
        {
            item.Stamp = DateTime.UtcNow;
            return HookResult.Continue;
        }
    }

    /// <summary>
    /// Renews the shadow token of a posting.
    /// </summary>
    private sealed class RenewPosting(Recorder recorder) : IBeforeUpdate<Posting>
    {
        public ValueTask<HookResult> BeforeUpdate(Posting item, WriteContext<Posting> context)
        {
            recorder.Events.Add("before");
            var stamp = context.DbContext.Entry(item).Property<long>("Stamp");
            stamp.CurrentValue++;
            return HookResult.Continue;
        }
    }

    /// <summary>
    /// Changes the account through a second context, in the write's transaction, after the write loaded it.
    /// </summary>
    private sealed class ConcurrentWriter(Recorder recorder, LedgerDb ledger) : IBeforeUpdate<Account>
    {
        public async ValueTask<HookResult> BeforeUpdate(Account item, WriteContext<Account> context)
        {
            recorder.Events.Add("concurrent");
            await using var other = ledger.NewContext();
            await other.Database.UseTransactionAsync(context.DbContext.Database.CurrentTransaction!.GetDbTransaction(), context.CancellationToken);
            var account = await other.Accounts.SingleAsync(a => a.Id == item.Id, context.CancellationToken);
            account.Name = "Other";
            account.Version = Guid.NewGuid();
            await other.SaveChangesAsync(context.CancellationToken);
            return HookResult.Continue;
        }
    }

    /// <summary>
    /// Closes an account by renaming it, instead of deleting it.
    /// </summary>
    private sealed class SoftDeleteAccount(Recorder recorder) : IAroundDelete<Account>
    {
        public ValueTask<HookResult> AroundDelete(Account item, WriteContext<Account> context, WriteStep next)
        {
            recorder.Events.Add("soft-delete");
            item.Name = "Closed";
            return HookResult.Continue;
        }
    }

    /// <summary>
    /// A soft delete written against <see cref="object"/>, the most general base type: it never calls the next step.
    /// </summary>
    private sealed class SoftDeleteAnything(Recorder recorder) : IAroundDelete<object>
    {
        public ValueTask<HookResult> AroundDelete(object item, WriteContext<object> context, WriteStep next)
        {
            recorder.Events.Add($"soft-delete:{context.EntityType.Name}");
            return HookResult.Continue;
        }
    }
}
