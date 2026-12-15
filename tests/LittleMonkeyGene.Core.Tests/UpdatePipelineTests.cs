using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Ledger;
using LittleMonkeyGene.Core.Tests.Shop;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

public sealed class UpdatePipelineTests : IDisposable
{
    private const int Hammer = 1;
    private const int Drill = 3;

    private readonly List<string> _sql = [];
    private readonly ShopDb _db;
    private readonly LedgerDb _ledger = LedgerDb.CreateSeeded();
    private readonly Recorder _recorder = new();

    public UpdatePipelineTests() => _db = ShopDb.CreateSeeded(_sql.Add);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _db.Dispose();
        _ledger.Dispose();
    }

    [Fact]
    public async Task Update_without_hooks_persists()
    {
        var result = await Update(_ => { }, Hammer, c => c.Set(p => p.Price, 11));

        result.Problem.Should().BeNull();
        StoredPrice(Hammer).Should().Be(11);
        result.Item.Should().BeOfType<Product>().Which.Price.Should().Be(11);
        result.Token.Should().BeNull();
    }

    [Fact]
    public async Task Stages_run_in_order()
    {
        await Update(
            p => p
                .AfterUpdateCommitted<UpdCommitted>()
                .AfterUpdate<UpdAfter>()
                .AroundUpdate<UpdAround>()
                .Validate<RecValidate>()
                .BeforeUpdate<UpdBefore>(),
            Hammer,
            c => c.Set(p => p.Price, 11));

        _recorder.Events.Should().Equal(["before", "validate", "around-in", "around-out", "after", "committed"]);
    }

    [Fact]
    public async Task Before_sees_original_and_changed()
    {
        await Update(p => p.BeforeUpdate<OriginalRecordingBefore>(), Hammer, c => c.Set(p => p.Price, 11).Set(p => p.Name, "Hammer"));

        // The name is set to the value it has, so it is not changed.
        _recorder.Events.Should().Equal(["original:10", "changed:Price"]);
    }

    [Fact]
    public async Task Validate_sees_before_changes()
    {
        var result = await Update(p => p.BeforeUpdate<NegativePriceBeforeUpdate>().Validate<PriceValidator>(), Hammer, c => c.Set(p => p.Price, 11));

        result.Problem!.Kind.Should().Be(ProblemKind.Invalid);
        StoredPrice(Hammer).Should().Be(10);
    }

    [Fact]
    public async Task Before_rejection_stops_everything()
    {
        var result = await Update(
            p => p.BeforeUpdate<RejectBeforeUpdate>().AfterUpdate<UpdAfter>().AfterUpdateCommitted<UpdCommitted>(),
            Hammer,
            c => c.Set(p => p.Price, 11));

        result.Problem.Should().NotBeNull();
        result.Item.Should().BeNull();
        StoredPrice(Hammer).Should().Be(10);
        _recorder.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task After_rejection_rolls_back()
    {
        var tracked = -1;

        var result = await Update(
            p => p.AfterUpdate<RejectAfterUpdate>().AfterUpdateCommitted<UpdCommitted>(),
            Hammer,
            c => c.Set(p => p.Price, 11),
            inspect: c => tracked = c.ChangeTracker.Entries().Count());

        result.Problem!.Kind.Should().Be(ProblemKind.Conflict);
        StoredPrice(Hammer).Should().Be(10);
        _recorder.Events.Should().BeEmpty();
        tracked.Should().Be(0);
    }

    [Fact]
    public async Task After_exception_rolls_back()
    {
        var update = () => Update(p => p.AfterUpdate<ThrowAfterUpdate>(), Hammer, c => c.Set(p => p.Price, 11));

        await update.Should().ThrowAsync<InvalidOperationException>();
        StoredPrice(Hammer).Should().Be(10);
    }

    [Fact]
    public async Task Committed_failure_does_not_change_result()
    {
        var result = await Update(
            p => p.AfterUpdateCommitted<ACommittedUpdateThrows>().AfterUpdateCommitted<BCommittedUpdateRecords>(),
            Hammer,
            c => c.Set(p => p.Price, 11));

        result.Problem.Should().BeNull();
        StoredPrice(Hammer).Should().Be(11);
        _recorder.Events.Should().Equal(["second-committed"]);
    }

    [Fact]
    public async Task After_step_changes_roll_back_with_a_later_rejection()
    {
        var result = await Update(
            p => p.AfterUpdate<CategoryAddingAfterUpdate>(order: 0).AfterUpdate<RejectAfterUpdate>(order: 1),
            Hammer,
            c => c.Set(p => p.Price, 11));

        result.Problem!.Kind.Should().Be(ProblemKind.Conflict);
        StoredPrice(Hammer).Should().Be(10);
        using var context = _db.NewContext(logged: false);
        context.Categories.Select(c => c.Name).ToList().Should().Equal(["Tools"]);
    }

    [Fact]
    public async Task Wrapper_that_skips_next_leaves_the_row_unchanged()
    {
        var modified = -1;

        var result = await Update(
            p => p.AroundUpdate<SkipAroundUpdate>(),
            Hammer,
            c => c.Set(p => p.Price, 11),
            inspect: c => modified = c.ChangeTracker.Entries().Count(e => e.State != EntityState.Unchanged));

        result.Problem.Should().BeNull();
        StoredPrice(Hammer).Should().Be(10);
        modified.Should().Be(0);
        result.Item.Should().BeOfType<Product>().Which.Price.Should().Be(10);
    }

    [Fact]
    public async Task Wrapper_that_skips_next_saves_what_it_staged_and_leaves_the_row_unchanged()
    {
        var result = await Update(p => p.AroundUpdate<CategoryAddingSkipAroundUpdate>(), Hammer, c => c.Set(p => p.Price, 11));

        result.Problem.Should().BeNull();
        StoredPrice(Hammer).Should().Be(10);
        using var context = _db.NewContext(logged: false);
        context.Categories.Select(c => c.Name).Order().ToList().Should().Equal(["Added", "Tools"]);
    }

    [Fact]
    public async Task Wrapper_that_skips_next_restores_an_owned_value_a_before_step_replaced()
    {
        var model = new ApiModelBuilder()
            .Entity<Account>("Accounts", a => a.BeforeUpdate<MoveAccount>().AroundUpdate<SkipAccount>())
            .Build();
        await using var provider = new ServiceCollection().AddScoped<MoveAccount>().AddScoped<SkipAccount>().BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await using var context = _ledger.NewContext();
        var operation = new OperationScope(scope.ServiceProvider, context, new ClaimsPrincipal());

        var result = await TestWrites.UpdateAsync(
            model.FindEntity(typeof(Account))!, 1, new Changes<Account>().Set(a => a.Name, "Renamed").List, null, operation, null, Ct);

        result.Problem.Should().BeNull();
        context.ChangeTracker.Entries().Should().OnlyContain(e => e.State == EntityState.Unchanged);
        result.Item.Should().BeOfType<Account>().Which.Address.City.Should().Be("Amsterdam");
        await using var check = _ledger.NewContext();
        var stored = await check.Accounts.AsNoTracking().SingleAsync(a => a.Id == 1, Ct);
        stored.Name.Should().Be("First");
        stored.Address.City.Should().Be("Amsterdam");
    }

    [Fact]
    public async Task Empty_change_list_runs_hooks_and_saves_nothing()
    {
        var result = await Update(p => p.BeforeUpdate<UpdBefore>().AfterUpdate<UpdAfter>(), Hammer, _ => { });

        result.Problem.Should().BeNull();
        _recorder.Events.Should().Equal(["before", "after"]);
        _sql.Should().NotContain(s => s.Contains("UPDATE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Denied_update_is_forbidden()
    {
        var result = await Update(p => p.Authorize<DenyUpdate>().BeforeUpdate<UpdBefore>(), Hammer, c => c.Set(p => p.Price, 11));

        result.Problem!.Kind.Should().Be(ProblemKind.Forbidden);
        StoredPrice(Hammer).Should().Be(10);
        _recorder.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task Read_denial_does_not_block_update()
    {
        var result = await Update(p => p.Authorize<DenyProducts>(), Hammer, c => c.Set(p => p.Price, 11));

        result.Problem.Should().BeNull();
        StoredPrice(Hammer).Should().Be(11);
    }

    [Fact]
    public async Task Hidden_row_is_not_found()
    {
        var result = await Update(p => p.BaseFilter<ITenantOwned, TenantFilter>(), Drill, c => c.Set(p => p.Price, 31));

        result.Problem.Should().Be(new Problem(ProblemKind.NotFound, "There is no Products with key 3."));
        StoredPrice(Drill).Should().Be(30);
    }

    [Fact]
    public async Task Missing_key_is_not_found()
    {
        var result = await Update(_ => { }, 99, c => c.Set(p => p.Price, 1));

        result.Problem.Should().Be(new Problem(ProblemKind.NotFound, "There is no Products with key 99."));
    }

    [Fact]
    public async Task Changing_the_key_is_invalid()
    {
        var result = await Update(p => p.BeforeUpdate<UpdBefore>(), Hammer, c => c.Set(p => p.Id, 7));

        result.Problem.Should().Be(new Problem(ProblemKind.Invalid, "'Id' of 'Products' cannot be changed: it is part of the key."));
        _recorder.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task Changing_a_navigation_is_invalid()
    {
        var result = await Update(_ => { }, Hammer, c => c.Set(p => p.Category, new Category()));

        result.Problem.Should().Be(new Problem(ProblemKind.Invalid, "'Category' of 'Products' cannot be changed: it is a navigation."));
    }

    [Fact]
    public async Task Changing_a_member_of_a_related_entity_is_invalid()
    {
        var result = await Update(_ => { }, Hammer, c => c.Set(p => p.Category.Name, "Other"));

        result.Problem.Should().Be(new Problem(ProblemKind.Invalid, "'Category.Name' of 'Products' cannot be changed: it belongs to a related entity."));
    }

    [Fact]
    public async Task Changing_an_unmapped_member_is_invalid()
    {
        var result = await Update(_ => { }, Hammer, [new PropertyChange(["Colour"], "red")]);

        result.Problem.Should().Be(new Problem(ProblemKind.Invalid, "'Colour' of 'Products' cannot be changed: Product.Colour is not part of the API."));
    }

    [Fact]
    public async Task Changing_an_empty_path_is_invalid()
    {
        var result = await Update(_ => { }, Hammer, [new PropertyChange([], 11.0)]);

        result.Problem.Should().Be(new Problem(ProblemKind.Invalid, "'' of 'Products' cannot be changed: it names no member."));
    }

    [Fact]
    public async Task Value_of_another_type_is_invalid()
    {
        var result = await Update(_ => { }, Hammer, [new PropertyChange(["Price"], "eleven")]);

        result.Problem.Should().Be(new Problem(ProblemKind.Invalid, "'Price' of 'Products' cannot be changed: it takes a Double, not a String."));
        StoredPrice(Hammer).Should().Be(10);
    }

    [Fact]
    public async Task Null_for_a_value_type_is_invalid()
    {
        var result = await Update(_ => { }, Hammer, [new PropertyChange(["Price"], null)]);

        result.Problem.Should().Be(new Problem(ProblemKind.Invalid, "'Price' of 'Products' cannot be changed: it takes a Double, not null."));
    }

    [Fact]
    public async Task Check_runs_before_authorization()
    {
        var result = await Update(p => p.Authorize<DenyUpdate>(), Hammer, c => c.Set(p => p.Id, 7));

        result.Problem!.Kind.Should().Be(ProblemKind.Invalid);
    }

    [Fact]
    public async Task Changing_a_token_is_invalid()
    {
        var result = await UpdateAccount(1, new Changes<Account>().Set(a => a.Version, Guid.NewGuid()).List);

        result.Problem.Should().Be(new Problem(ProblemKind.Invalid, "'Version' of 'Accounts' cannot be changed: it is a concurrency token."));
    }

    [Fact]
    public async Task Changing_a_shadow_token_is_invalid()
    {
        var result = await UpdatePosting(1, [new PropertyChange(["Stamp"], 1L)]);

        result.Problem.Should().Be(new Problem(ProblemKind.Invalid, "'Stamp' of 'Postings' cannot be changed: it is a concurrency token."));
    }

    [Fact]
    public async Task Changing_an_owned_member_persists()
    {
        var result = await UpdateAccount(1, new Changes<Account>().Set(a => a.Address.City, "Leiden").List);

        result.Problem.Should().BeNull();
        await using var context = _ledger.NewContext();
        (await context.Accounts.SingleAsync(a => a.Id == 1, Ct)).Address.City.Should().Be("Leiden");
    }

    [Fact]
    public async Task Overlapping_changes_are_invalid()
    {
        var result = await UpdateAccount(
            1,
            new Changes<Account>().Set(a => a.Address, new Address { City = "Leiden" }).Set(a => a.Address.City, "Delft").List);

        result.Problem.Should().Be(new Problem(
            ProblemKind.Invalid,
            "'Address.City' of 'Accounts' cannot be changed: 'Address' is changed in the same update."));
    }

    [Fact]
    public async Task Update_result_carries_the_token()
    {
        var result = await UpdateAccount(1, new Changes<Account>().Set(a => a.Name, "Renamed").List);

        result.Problem.Should().BeNull();
        result.Token.Should().Be(ConcurrencyToken.From([LedgerDb.FirstVersion]));
    }

    [Fact]
    public async Task Derived_row_is_refused_and_nothing_stays_tracked()
    {
        var tracked = -1;

        var result = await UpdateAccount(
            3,
            new Changes<Account>().Set(a => a.Name, "Renamed").List,
            inspect: c => tracked = c.ChangeTracker.Entries().Count());

        result.Problem!.Kind.Should().Be(ProblemKind.Invalid);
        tracked.Should().Be(0);
    }

    [Fact]
    public async Task Retry_relocates_the_target()
    {
        var result = await Update(p => p.BeforeUpdate<FailOnceBeforeUpdate>(), Hammer, c => c.Set(p => p.Price, 11), retrying: true);

        result.Problem.Should().BeNull();
        _recorder.Events.Should().Equal(["before", "failed", "before"]);
        StoredPrice(Hammer).Should().Be(11);
        _sql.Count(s => s.Contains("UPDATE", StringComparison.Ordinal)).Should().Be(1);
    }

    [Fact]
    public async Task Retry_gives_hooks_the_values_of_the_new_attempt()
    {
        await Update(
            p => p.BeforeUpdate<OriginalRecordingBefore>(order: 0).BeforeUpdate<FailOnceBeforeUpdate>(order: 1),
            Hammer,
            c => c.Set(p => p.Price, 11),
            retrying: true);

        _recorder.Events.Should().Equal(["original:10", "changed:Price", "before", "failed", "original:10", "changed:Price", "before"]);
    }

    [Fact]
    public async Task Pending_changes_throw()
    {
        var update = () => Update(
            _ => { },
            Hammer,
            c => c.Set(p => p.Price, 11),
            arrange: c => c.Products.Single(p => p.Id == 2).Price = 99);

        (await update.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*an update of 'Products'*");
    }

    private double StoredPrice(int id)
    {
        using var context = _db.NewContext(logged: false);
        return context.Products.Single(p => p.Id == id).Price;
    }

    private Task<WriteResult> Update(
        Action<EntityBuilder<Product>> configure,
        object key,
        Action<Changes<Product>> changes,
        bool retrying = false,
        Action<ShopContext>? arrange = null,
        Action<ShopContext>? inspect = null)
    {
        var list = new Changes<Product>();
        changes(list);
        return Update(configure, key, list.List, retrying, arrange, inspect);
    }

    private async Task<WriteResult> Update(
        Action<EntityBuilder<Product>> configure,
        object key,
        IReadOnlyList<PropertyChange> changes,
        bool retrying = false,
        Action<ShopContext>? arrange = null,
        Action<ShopContext>? inspect = null)
    {
        var model = new ApiModelBuilder()
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", configure)
            .Build();
        await using var provider = Services().BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await using var context = _db.NewContext(retrying: retrying);
        arrange?.Invoke(context);
        var operation = new OperationScope(scope.ServiceProvider, context, new ClaimsPrincipal());
        var result = await TestWrites.UpdateAsync(model.FindEntity(typeof(Product))!, key, changes, null, operation, null, Ct);
        inspect?.Invoke(context);
        return result;
    }

    private Task<WriteResult> UpdateAccount(int key, IReadOnlyList<PropertyChange> changes, Action<LedgerContext>? inspect = null)
        => UpdateLedger(typeof(Account), key, changes, inspect);

    private Task<WriteResult> UpdatePosting(int key, IReadOnlyList<PropertyChange> changes)
        => UpdateLedger(typeof(Posting), key, changes, null);

    private async Task<WriteResult> UpdateLedger(Type type, int key, IReadOnlyList<PropertyChange> changes, Action<LedgerContext>? inspect)
    {
        var model = new ApiModelBuilder()
            .Entity<Account>("Accounts", _ => { })
            .Entity<SavingsAccount>("Savings", _ => { })
            .Entity<Posting>("Postings", _ => { })
            .Build();
        await using var provider = new ServiceCollection().BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await using var context = _ledger.NewContext();
        var operation = new OperationScope(scope.ServiceProvider, context, new ClaimsPrincipal());
        var result = await TestWrites.UpdateAsync(model.FindEntity(type)!, key, changes, null, operation, null, Ct);
        inspect?.Invoke(context);
        return result;
    }

    private ServiceCollection Services()
    {
        var services = new ServiceCollection();
        services.AddSingleton(_recorder);
        services.AddSingleton<ICurrentTenant>(new FixedTenant(1));
        foreach (var hook in typeof(RecBefore).Assembly.GetTypes().Where(t => t.Namespace == typeof(RecBefore).Namespace && t.IsClass && !t.IsAbstract && t.GetInterfaces().Any(i => i.IsGenericType && i.Namespace == "LittleMonkeyGene")))
        {
            if (hook != typeof(MissingService))
            {
                services.AddScoped(hook);
            }
        }

        return services;
    }

    /// <summary>
    /// Moves the account by giving it a new address value.
    /// </summary>
    private sealed class MoveAccount : IBeforeUpdate<Account>
    {
        public ValueTask<HookResult> BeforeUpdate(Account item, WriteContext<Account> context)
        {
            item.Address = new Address { City = "Leiden" };
            return HookResult.Continue;
        }
    }

    private sealed class SkipAccount : IAroundUpdate<Account>
    {
        public ValueTask<HookResult> AroundUpdate(Account item, WriteContext<Account> context, WriteStep next) => HookResult.Continue;
    }
}
