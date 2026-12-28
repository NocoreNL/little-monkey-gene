using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Shop;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

/// <summary>
/// In-process writes and a hidden property: <c>Item.CostPrice</c> and <c>SpecialItem.Margin</c> are hidden. An insert
/// resets the caller's value before its steps run, so only a step sets it; every hook, the committed ones included,
/// sees the real value; what the write hands back to its caller carries the default, reset in place after the last
/// committed hook, and is no longer tracked, so no later save of the context stores the default. Each test that checks
/// a default has a control: the same call on a host that hides nothing gives the real value.
/// </summary>
public sealed class HiddenPropertyWriteTests : IDisposable
{
    // Distinctive values, so that a value that survives the reset cannot be a default or a coincidence.
    private const int Cost = 73519;
    private const int SpecialCost = 61423;
    private const int Margin = 42197;
    private const int CallerCost = 11173;
    private const int StepCost = 35791;

    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity([new Claim("sub", "user")], "test"));

    private readonly TestDatabase _database = TestDatabase.Create();
    private readonly Observed _observed = new();
    private readonly List<ServiceProvider> _providers = [];

    public HiddenPropertyWriteTests()
    {
        using var context = NewContext();
        context.Database.EnsureCreated();
        context.Items.AddRange(
            new Item { Id = 1, Name = "Hammer", CostPrice = Cost, Revision = 5, Size = new Size { Width = 3 } },
            new SpecialItem { Id = 2, Name = "Gold saw", CostPrice = SpecialCost, Margin = Margin, Grade = "A+", Revision = 8 });
        context.Shelves.Add(new Shelf { Id = 1, Name = "Tools" });
        context.SaveChanges();
        foreach (var item in context.Items)
        {
            item.ShelfId = 1;
        }

        context.SaveChanges();
        _database.ResetKeySequences(context);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Insert_resets_caller_value_and_a_step_can_set_it()
    {
        var control = await Api(Plain()).InsertAsync(new Item { Name = "plain", CostPrice = CallerCost }, Ct);
        (await Stored(control.Value.Id)).CostPrice.Should().Be(CallerCost);
        _observed.Values.Should().Equal($"before {CallerCost}", $"after {CallerCost}", $"committed {CallerCost}");
        _observed.Values.Clear();

        var caller = Api(Hidden());
        var plain = await caller.InsertAsync(new Item { Name = "plain", CostPrice = CallerCost }, Ct);
        var stepped = await caller.InsertAsync(new Item { Name = "stepped", CostPrice = CallerCost }, Ct);

        // The step saw the default, not the caller's value; it set its own, which is stored.
        _observed.Values.Should().Equal(
            "before ",
            "after ",
            "committed ",
            "before ",
            $"after {StepCost}",
            $"committed {StepCost}");
        (await Stored(plain.Value.Id)).CostPrice.Should().BeNull();
        (await Stored(stepped.Value.Id)).CostPrice.Should().Be(StepCost);
    }

    [Fact]
    public async Task Insert_writes_the_key_back_and_resets_hidden_on_the_callers_object()
    {
        var controlItem = new Item { Name = "stepped", CostPrice = CallerCost };
        var control = await Api(Plain()).InsertAsync(controlItem, Ct);
        control.Value.Should().BeSameAs(controlItem);
        controlItem.CostPrice.Should().Be(StepCost);
        var controlSpecial = new SpecialItem { Name = "stepped", Margin = 7, Grade = "B" };
        await Api(Plain()).InsertAsync<Item>(controlSpecial, Ct);
        controlSpecial.Margin.Should().Be(7);

        var caller = Api(Hidden());
        var item = new Item { Name = "stepped", CostPrice = CallerCost };
        var special = new SpecialItem { Name = "stepped", CostPrice = CallerCost, Margin = 7, Grade = "B" };
        var inserted = await caller.InsertAsync(item, Ct);
        var insertedSpecial = await caller.InsertAsync<Item>(special, Ct);

        inserted.Value.Should().BeSameAs(item);
        item.Id.Should().BeGreaterThan(controlSpecial.Id);
        item.Name.Should().Be("stepped");
        item.CostPrice.Should().BeNull();
        insertedSpecial.Value.Should().BeSameAs(special);
        special.Id.Should().Be(item.Id + 1);
        special.CostPrice.Should().BeNull();
        special.Margin.Should().BeNull();
        special.Grade.Should().Be("B");

        // The derived type's own hidden property was reset before the steps too, so the caller's margin was not stored.
        var stored = (SpecialItem)await Stored(special.Id);
        stored.CostPrice.Should().Be(StepCost);
        stored.Margin.Should().BeNull();
    }

    [Fact]
    public async Task Rejected_insert_leaves_the_default_on_the_callers_object()
    {
        // The validator rejects after the step set the value: the caller's object must not carry what the step set.
        var controlItem = new Item { Name = "stepped reject", CostPrice = CallerCost };
        var control = await Api(Plain()).InsertAsync(controlItem, Ct);
        control.IsSuccess.Should().BeFalse();
        controlItem.CostPrice.Should().Be(StepCost);

        var item = new Item { Name = "stepped reject", CostPrice = CallerCost };
        var result = await Api(Hidden()).InsertAsync(item, Ct);

        result.IsSuccess.Should().BeFalse();
        result.Problem!.Kind.Should().Be(ProblemKind.Invalid);
        item.CostPrice.Should().BeNull();
    }

    [Fact]
    public async Task Committed_hook_sees_the_real_value()
    {
        var caller = Api(Hidden());

        var inserted = await caller.InsertAsync(new Item { Name = "stepped" }, Ct);
        var updated = await caller.UpdateAsync<Item>(1, c => c.Set(i => i.Name, "Mallet"), cancellationToken: Ct);
        var replaced = await caller.ReplaceAsync<Item>(new SpecialItem { Id = 2, Name = "Silver saw", Grade = "B", Revision = 8 }, cancellationToken: Ct);

        // Every hook saw the real value, the committed ones included; only the caller gets the default.
        _observed.Values.Should().Equal(
            "before ",
            $"after {StepCost}",
            $"committed {StepCost}",
            $"before update {Cost}",
            $"update committed {Cost}",
            $"before update {SpecialCost} margin {Margin}",
            $"update committed {SpecialCost} margin {Margin}");
        inserted.Value.CostPrice.Should().BeNull();
        updated.Value.Item.CostPrice.Should().BeNull();
        replaced.Value.Item.CostPrice.Should().BeNull();
        ((SpecialItem)replaced.Value.Item).Margin.Should().BeNull();
    }

    [Fact]
    public async Task Replace_keeps_the_database_value()
    {
        // Control: without hiding, a replace stores the item's value.
        var control = await Api(Plain()).ReplaceAsync(new Item { Id = 1, Name = "Mallet", CostPrice = CallerCost, Revision = 5 }, cancellationToken: Ct);
        control.Value.Item.CostPrice.Should().Be(CallerCost);
        (await Stored(1)).CostPrice.Should().Be(CallerCost);

        var caller = Api(Hidden());
        var replaced = await caller.ReplaceAsync<Item>(
            new SpecialItem { Id = 2, Name = "Silver saw", CostPrice = CallerCost, Margin = 9, Grade = "B", Revision = 8 },
            cancellationToken: Ct);

        replaced.IsSuccess.Should().BeTrue();
        var stored = (SpecialItem)await Stored(2);
        stored.Name.Should().Be("Silver saw");
        stored.Grade.Should().Be("B");
        stored.CostPrice.Should().Be(SpecialCost);
        stored.Margin.Should().Be(Margin);
    }

    [Fact]
    public async Task Write_results_carry_the_default()
    {
        var plain = Api(Plain());
        var controlUpdate = await plain.UpdateAsync<Item>(1, c => c.Set(i => i.Name, "Mallet"), cancellationToken: Ct);
        var controlReplace = await plain.ReplaceAsync(new Item { Id = 1, Name = "Hammer", CostPrice = Cost, Revision = 5 }, cancellationToken: Ct);
        controlUpdate.Value.Item.CostPrice.Should().Be(Cost);
        controlReplace.Value.Item.CostPrice.Should().Be(Cost);

        var caller = Api(Hidden());
        var updated = await caller.UpdateAsync<Item>(1, c => c.Set(i => i.Name, "Mallet"), cancellationToken: Ct);
        var replaced = await caller.ReplaceAsync(new Item { Id = 1, Name = "Sledge", Revision = 5 }, cancellationToken: Ct);

        updated.Value.Item.Name.Should().Be("Mallet");
        updated.Value.Item.CostPrice.Should().BeNull();
        replaced.Value.Item.Name.Should().Be("Sledge");
        replaced.Value.Item.CostPrice.Should().BeNull();
        (await Stored(1)).CostPrice.Should().Be(Cost);
    }

    [Fact]
    public async Task Versioned_result_keeps_its_token()
    {
        var control = await Api(Plain()).UpdateAsync<Item>(1, c => c.Set(i => i.Name, "Mallet"), cancellationToken: Ct);
        control.Value.Token.Should().NotBeNull();

        var caller = Api(Hidden());
        var updated = await caller.UpdateAsync<Item>(1, c => c.Set(i => i.Name, "Sledge"), control.Value.Token, Ct);
        var replaced = await caller.ReplaceAsync(new Item { Id = 1, Name = "Hammer", Revision = 5 }, updated.Value.Token, Ct);

        updated.Value.Item.CostPrice.Should().BeNull();
        updated.Value.Token.Should().Be(control.Value.Token);
        replaced.Value.Item.CostPrice.Should().BeNull();
        replaced.Value.Token.Should().Be(control.Value.Token);
        var read = await caller.Query<Item>().Where(i => i.Id == 1).WithConcurrencyTokens().FirstOrDefaultAsync(Ct);
        read.Value!.Token.Should().Be(replaced.Value.Token);
    }

    [Fact]
    public async Task Derived_type_own_hidden_property_is_reset()
    {
        var control = await Api(Plain()).UpdateAsync<Item>(2, c => c.Set(i => i.Name, "Silver saw"), cancellationToken: Ct);
        var controlSpecial = control.Value.Item.Should().BeOfType<SpecialItem>().Which;
        controlSpecial.CostPrice.Should().Be(SpecialCost);
        controlSpecial.Margin.Should().Be(Margin);

        var updated = await Api(Hidden()).UpdateAsync<Item>(2, c => c.Set(i => i.Name, "Bronze saw"), cancellationToken: Ct);

        var special = updated.Value.Item.Should().BeOfType<SpecialItem>().Which;
        special.Name.Should().Be("Bronze saw");
        special.Grade.Should().Be("A+");
        special.CostPrice.Should().BeNull();
        special.Margin.Should().BeNull();
        var stored = (SpecialItem)await Stored(2);
        stored.CostPrice.Should().Be(SpecialCost);
        stored.Margin.Should().Be(Margin);
    }

    [Fact]
    public async Task Request_scoped_SaveChanges_after_a_write_does_not_store_the_default()
    {
        var provider = Provider(Hidden());
        await using var scope = provider.CreateAsyncScope();
        var caller = RequestCallers.Create<StoreContext>(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<ContextModel<StoreContext>>().Model, User, [], null);
        var db = scope.ServiceProvider.GetRequiredService<StoreContext>();

        var inserted = await caller.InsertAsync(new Item { Name = "stepped" }, Ct);
        var updated = await caller.UpdateAsync<Item>(1, c => c.Set(i => i.Name, "Mallet"), cancellationToken: Ct);
        var replaced = await caller.ReplaceAsync<Item>(new SpecialItem { Id = 2, Name = "Silver saw", Grade = "B", Revision = 8 }, cancellationToken: Ct);
        inserted.Value.CostPrice.Should().BeNull();
        updated.Value.Item.CostPrice.Should().BeNull();
        replaced.Value.Item.CostPrice.Should().BeNull();

        // The host saves the request's context after the writes, and again after changing what it reads itself. The
        // written entities left the context, the hammer's owned size with it.
        db.ChangeTracker.Entries().Should().BeEmpty();
        (await db.SaveChangesAsync(Ct)).Should().Be(0);
        var hammer = await db.Items.SingleAsync(i => i.Id == 1, Ct);
        hammer.CostPrice.Should().Be(Cost, "the host's own read is not the caller's result");
        hammer.Size!.Width.Should().Be(3);
        hammer.Name = "Claw hammer";
        db.Entry(updated.Value.Item).State.Should().Be(EntityState.Detached);
        await db.SaveChangesAsync(Ct);

        (await Stored(inserted.Value.Id)).CostPrice.Should().Be(StepCost);
        (await Stored(1)).CostPrice.Should().Be(Cost);
        (await Stored(1)).Name.Should().Be("Claw hammer");
        var special = (SpecialItem)await Stored(2);
        special.CostPrice.Should().Be(SpecialCost);
        special.Margin.Should().Be(Margin);
    }

    [Fact]
    public async Task Action_unit_of_work_does_not_store_the_default()
    {
        var control = await Api(Plain()).InvokeOperationAsync<Item>("Rework", null, null, null, new IdArgs(1), Ct);
        control.Value.CostPrice.Should().Be(Cost);
        _observed.Captured.Should().AllSatisfy(i => i.CostPrice.Should().NotBeNull());
        _observed.Values.Clear();
        _observed.Captured.Clear();

        var result = await Api(Hidden()).InvokeOperationAsync<Item>("Rework", null, null, null, new IdArgs(2), Ct);

        // Inside the unit the body and every hook see the real value; the body's direct change and its second write
        // save the entity again in the unit, after the first write handed it back.
        result.IsSuccess.Should().BeTrue();
        result.Value.Name.Should().Be("Again");
        result.Value.CostPrice.Should().BeNull();
        _observed.Values.Should().Equal(
            $"before update {SpecialCost} margin {Margin}",
            $"body update {SpecialCost}",
            "before ",
            $"after {StepCost}",
            $"body insert {StepCost}",
            $"before update {SpecialCost} margin {Margin}",
            $"update committed {SpecialCost} margin {Margin}",
            $"committed {StepCost}",
            $"update committed {SpecialCost} margin {Margin}",
            $"callback {SpecialCost} {StepCost}");

        // Once the unit's after-commit work is done, what the writes handed back carries the default.
        _observed.Captured.Should().HaveCount(3).And.AllSatisfy(i => i.CostPrice.Should().BeNull());
        var stored = (SpecialItem)await Stored(2);
        stored.Name.Should().Be("Again");
        stored.Grade.Should().Be("A+!");
        stored.CostPrice.Should().Be(SpecialCost);
        stored.Margin.Should().Be(Margin);
        (await Stored(_observed.Captured[1].Id)).CostPrice.Should().Be(StepCost);
    }

    [Fact]
    public async Task Bound_action_returning_its_tracked_target_returns_the_default()
    {
        var control = await Api(Plain()).InvokeOperationAsync<Item>("Rename", typeof(Item), 2, null, NoArgs.Value, Ct);
        var controlSpecial = control.Value.Should().BeOfType<SpecialItem>().Which;
        controlSpecial.CostPrice.Should().Be(SpecialCost);
        controlSpecial.Margin.Should().Be(Margin);
        _observed.Values.Clear();

        var result = await Api(Hidden()).InvokeOperationAsync<Item>("Rename", typeof(Item), 2, null, NoArgs.Value, Ct);

        _observed.Values.Should().Equal($"Rename {SpecialCost} margin {Margin}");
        var special = result.Value.Should().BeOfType<SpecialItem>().Which;
        special.Name.Should().Be("Gold saw!!", "the control renamed it once already");
        special.CostPrice.Should().BeNull();
        special.Margin.Should().BeNull();
        var stored = (SpecialItem)await Stored(2);
        stored.CostPrice.Should().Be(SpecialCost);
        stored.Margin.Should().Be(Margin);
    }

    [Fact]
    public async Task Derived_result_type_is_reset()
    {
        // The action's declared result is the derived type, which has an entity set of its own.
        static ApiModel WithSpecials(Func<ApiConfiguration<StoreContext>, ApiConfiguration<StoreContext>> configure)
            => ApiModelBuilder.For<StoreContext>()
                .Entity<Item>("Items", _ => { })
                .Entity<SpecialItem>("SpecialItems", _ => { })
                .Action<Special, IdArgs, SpecialItem>("Special")
                .Configure(r => configure(new ApiConfiguration<StoreContext>(r)))
                .Build();

        var control = await Api(WithSpecials(static api => api)).InvokeOperationAsync<SpecialItem>("Special", null, null, null, new IdArgs(2), Ct);
        control.Value.CostPrice.Should().Be(SpecialCost);
        control.Value.Margin.Should().Be(Margin);

        var hidden = WithSpecials(static api => api.Hide<Item>(i => i.CostPrice).Hide<SpecialItem>(s => s.Margin));
        var result = await Api(hidden).InvokeOperationAsync<SpecialItem>("Special", null, null, null, new IdArgs(2), Ct);

        result.Value.Grade.Should().Be("A+");
        result.Value.CostPrice.Should().BeNull();
        result.Value.Margin.Should().BeNull();
    }

    [Fact]
    public async Task Host_SaveChanges_after_an_action_result_does_not_store_the_default()
    {
        var provider = Provider(Hidden());
        await using var scope = provider.CreateAsyncScope();
        var caller = RequestCallers.Create<StoreContext>(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<ContextModel<StoreContext>>().Model, User, [], null);
        var db = scope.ServiceProvider.GetRequiredService<StoreContext>();

        var bound = await caller.InvokeOperationAsync<Item>("Rename", typeof(Item), 2, null, NoArgs.Value, Ct);
        var reworked = await caller.InvokeOperationAsync<Item>("Rework", null, null, null, new IdArgs(1), Ct);
        bound.Value.CostPrice.Should().BeNull();
        reworked.Value.CostPrice.Should().BeNull();

        // The host keeps using the request's context: it saves, then changes the entities through its own reads.
        await db.SaveChangesAsync(Ct);
        foreach (var item in await db.Items.OrderBy(i => i.Id).ToListAsync(Ct))
        {
            item.Name += "?";
        }

        await db.SaveChangesAsync(Ct);

        var hammer = await Stored(1);
        hammer.Name.Should().Be("Again?");
        hammer.CostPrice.Should().Be(Cost);
        var special = (SpecialItem)await Stored(2);
        special.Name.Should().Be("Gold saw!?");
        special.CostPrice.Should().Be(SpecialCost);
        special.Margin.Should().Be(Margin);
    }

    [Fact]
    public async Task Graph_the_host_loaded_keeps_the_written_entity_detached_with_the_default()
    {
        var provider = Provider(Hidden());
        await using var scope = provider.CreateAsyncScope();
        var caller = RequestCallers.Create<StoreContext>(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<ContextModel<StoreContext>>().Model, User, [], null);
        var db = scope.ServiceProvider.GetRequiredService<StoreContext>();
        var shelf = await db.Shelves.Include(s => s.Items.OrderBy(i => i.Id)).SingleAsync(Ct);
        var hammer = shelf.Items[0];
        hammer.CostPrice.Should().Be(Cost);

        var updated = await caller.UpdateAsync<Item>(1, c => c.Set(i => i.Name, "Mallet"), cancellationToken: Ct);

        // The write located the host's tracked instance; detaching it does not take it out of the host's graph.
        updated.Value.Item.Should().BeSameAs(hammer);
        db.Entry(hammer).State.Should().Be(EntityState.Detached);
        hammer.CostPrice.Should().BeNull();
        shelf.Items.Should().Contain(hammer);

        // A plain save without re-attaching the graph stores nothing. Re-attaching it would store the default: the
        // documented rule is to reload such a graph instead.
        (await db.SaveChangesAsync(Ct)).Should().Be(0);
        var stored = await Stored(1);
        stored.Name.Should().Be("Mallet");
        stored.CostPrice.Should().Be(Cost);
    }

    [Fact]
    public async Task Insert_refused_for_pending_changes_leaves_the_hosts_object_untouched()
    {
        var provider = Provider(Hidden());
        await using var scope = provider.CreateAsyncScope();
        var caller = RequestCallers.Create<StoreContext>(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<ContextModel<StoreContext>>().Model, User, [], null);
        var db = scope.ServiceProvider.GetRequiredService<StoreContext>();
        var item = new Item { Name = "stepped", CostPrice = CallerCost };
        db.Add(item);

        var insert = () => caller.InsertAsync(item, Ct);

        await insert.Should().ThrowAsync<InvalidOperationException>().WithMessage("*pending changes*");
        db.Entry(item).State.Should().Be(EntityState.Added);
        item.CostPrice.Should().Be(CallerCost);
        _observed.Values.Should().BeEmpty();
    }

    [Fact]
    public async Task Retried_insert_stores_the_step_value_and_returns_the_default()
    {
        var controlItem = new Item { Name = "stepped retry", CostPrice = CallerCost };
        var control = await Api(Plain(), retrying: true).InsertAsync(controlItem, Ct);
        control.IsSuccess.Should().BeTrue();
        controlItem.CostPrice.Should().Be(StepCost);
        _observed.Values.Clear();
        _observed.Failed = false;

        var item = new Item { Name = "stepped retry", CostPrice = CallerCost };
        var result = await Api(Hidden(), retrying: true).InsertAsync(item, Ct);

        // The first attempt failed after its steps; the second started from the default again, and its step set it.
        result.IsSuccess.Should().BeTrue();
        _observed.Values.Should().Equal("before ", $"after {StepCost}", "before ", $"after {StepCost}", $"committed {StepCost}");
        item.CostPrice.Should().BeNull();
        (await Stored(item.Id)).CostPrice.Should().Be(StepCost);
    }

    [Fact]
    public async Task Rejected_insert_inside_an_action_leaves_the_default()
    {
        var control = await Api(Plain()).InvokeOperationAsync<NoResult>("InsertRejected", null, null, null, NoArgs.Value, Ct);
        control.Problem!.Kind.Should().Be(ProblemKind.Invalid);
        _observed.Values.Should().Equal($"before {CallerCost}", $"body rejected {StepCost}");
        _observed.Values.Clear();

        var result = await Api(Hidden()).InvokeOperationAsync<NoResult>("InsertRejected", null, null, null, NoArgs.Value, Ct);

        result.Problem!.Kind.Should().Be(ProblemKind.Invalid);
        _observed.Values.Should().Equal("before ", "body rejected ");
        await using var check = NewContext();
        (await check.Items.CountAsync(Ct)).Should().Be(2);
    }

    public void Dispose()
    {
        foreach (var provider in _providers)
        {
            provider.Dispose();
        }

        _database.Dispose();
    }

    private static ApiModel Hidden()
        => Build(static api => api.Hide<Item>(i => i.CostPrice).Hide<SpecialItem>(s => s.Margin));

    private static ApiModel Plain() => Build(static api => api);

    private static ApiModel Build(Func<ApiConfiguration<StoreContext>, ApiConfiguration<StoreContext>> configure)
        => ApiModelBuilder.For<StoreContext>()
            .Entity<Item>("Items", e => e
                .BeforeInsert<CostStep>()
                .Validate<RejectNamed>()
                .AfterInsert<AfterInsertRecorder>()
                .AfterInsert<FailOnceAfterInsert>()
                .AfterInsertCommitted<InsertCommittedRecorder>()
                .BeforeUpdate<BeforeUpdateRecorder>()
                .AfterUpdateCommitted<UpdateCommittedRecorder>())
            .Action<Rework, IdArgs, Item>("Rework")
            .Action<InsertRejected, NoArgs, NoResult>("InsertRejected")
            .BoundAction<Rename, Item, NoArgs, Item>("Rename")
            .Configure(r => configure(new ApiConfiguration<StoreContext>(r)))
            .Build();

    private static string Describe(Item item)
        => item is SpecialItem special ? $"{item.CostPrice} margin {special.Margin}" : $"{item.CostPrice}";

    private ApiCaller<StoreContext> Api(ApiModel model, bool retrying = false)
        => Provider(model, retrying).GetRequiredService<IApi<StoreContext>>().For(User);

    private ServiceProvider Provider(ApiModel model, bool retrying = false)
    {
        var services = new ServiceCollection();
        services.AddDbContext<StoreContext>(o => _database.Use(
            o,
            executionStrategy: retrying ? dependencies => new RetryOnTransientTestException(dependencies) : null));
        services.AddSingleton(_observed);
        services.AddScoped<CostStep>();
        services.AddScoped<RejectNamed>();
        services.AddScoped<AfterInsertRecorder>();
        services.AddScoped<FailOnceAfterInsert>();
        services.AddScoped<InsertRejected>();
        services.AddScoped<InsertCommittedRecorder>();
        services.AddScoped<BeforeUpdateRecorder>();
        services.AddScoped<UpdateCommittedRecorder>();
        services.AddScoped<Rework>();
        services.AddScoped<Special>();
        services.AddScoped<Rename>();
        services.AddTestModel<StoreContext>(model);
        services.AddInProcessApi<StoreContext>();
        var provider = services.BuildServiceProvider();
        _providers.Add(provider);
        return provider;
    }

    private StoreContext NewContext() => new(_database.Use(new DbContextOptionsBuilder<StoreContext>()).Options);

    private async Task<Item> Stored(int id)
    {
        await using var context = NewContext();
        return await context.Items.AsNoTracking().SingleAsync(i => i.Id == id, Ct);
    }

    public class Item
    {
        public int Id { get; set; }

        public string Name { get; set; } = string.Empty;

        public int? CostPrice { get; set; }

        [ConcurrencyCheck]
        public int Revision { get; set; }

        public Size? Size { get; set; }

        public int? ShelfId { get; set; }
    }

    public class Shelf
    {
        public int Id { get; set; }

        public string Name { get; set; } = string.Empty;

        public List<Item> Items { get; } = [];
    }

    [Owned]
    public class Size
    {
        public int Width { get; set; }
    }

    public class SpecialItem : Item
    {
        public int? Margin { get; set; }

        public string Grade { get; set; } = string.Empty;
    }

    public sealed class StoreContext(DbContextOptions<StoreContext> options) : DbContext(options)
    {
        public DbSet<Item> Items => Set<Item>();

        public DbSet<Shelf> Shelves => Set<Shelf>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<SpecialItem>();
    }

    private sealed record IdArgs(int Id);

    private sealed class Observed
    {
        public List<string> Values { get; } = [];

        public List<Item> Captured { get; } = [];

        public bool Failed { get; set; }
    }

    // Records what the step sees, then sets the value for an item whose name asks for it.
    private sealed class CostStep(Observed observed) : IBeforeInsert<Item>
    {
        public ValueTask<HookResult> BeforeInsert(Item item, WriteContext<Item> context)
        {
            observed.Values.Add($"before {item.CostPrice}");
            if (item.Name.StartsWith("stepped", StringComparison.Ordinal))
            {
                item.CostPrice = StepCost;
            }

            return HookResult.Continue;
        }
    }

    private sealed class RejectNamed : IValidate<Item>
    {
        public ValueTask<HookResult> Validate(Item item, WriteContext<Item> context)
            => item.Name == "stepped reject" ? HookResult.Reject(ProblemKind.Invalid, "Rejected.") : HookResult.Continue;
    }

    private sealed class AfterInsertRecorder(Observed observed) : IAfterInsert<Item>
    {
        public ValueTask<HookResult> AfterInsert(Item item, WriteContext<Item> context)
        {
            observed.Values.Add($"after {item.CostPrice}");
            return HookResult.Continue;
        }
    }

    // Fails the first attempt of a retried insert after its steps, as a transient fault would.
    private sealed class FailOnceAfterInsert(Observed observed) : IAfterInsert<Item>
    {
        public ValueTask<HookResult> AfterInsert(Item item, WriteContext<Item> context)
        {
            if (item.Name == "stepped retry" && !observed.Failed)
            {
                observed.Failed = true;
                throw new TransientTestException();
            }

            return HookResult.Continue;
        }
    }

    private sealed class InsertCommittedRecorder(Observed observed) : IAfterInsertCommitted<Item>
    {
        public ValueTask AfterInsertCommitted(Item item, WriteContext<Item> context)
        {
            observed.Values.Add($"committed {item.CostPrice}");
            return ValueTask.CompletedTask;
        }
    }

    private sealed class BeforeUpdateRecorder(Observed observed) : IBeforeUpdate<Item>
    {
        public ValueTask<HookResult> BeforeUpdate(Item item, WriteContext<Item> context)
        {
            observed.Values.Add($"before update {Describe(item)}");
            return HookResult.Continue;
        }
    }

    private sealed class UpdateCommittedRecorder(Observed observed) : IAfterUpdateCommitted<Item>
    {
        public ValueTask AfterUpdateCommitted(Item item, WriteContext<Item> context)
        {
            observed.Values.Add($"update committed {Describe(item)}");
            return ValueTask.CompletedTask;
        }
    }

    // Writes through ctx.Api, then saves the same entity again in the unit: a direct change, which the next write
    // flushes, and a second write. Captures what the writes handed back.
    private sealed class Rework(Observed observed) : IAction<IdArgs, Item>
    {
        public async ValueTask<ApiResult<Item>> InvokeAsync(IdArgs args, ActionContext context, CancellationToken cancellationToken)
        {
            var updated = await context.Api.UpdateAsync<Item>(args.Id, c => c.Set(i => i.Name, "Reworked"), cancellationToken: cancellationToken);
            observed.Values.Add($"body update {updated.Value.Item.CostPrice}");
            var inserted = await context.Api.InsertAsync(new Item { Name = "stepped", CostPrice = CallerCost }, cancellationToken);
            observed.Values.Add($"body insert {inserted.Value.CostPrice}");

            var tracked = await context.Db.Set<Item>().SingleAsync(i => i.Id == args.Id, cancellationToken);
            if (tracked is SpecialItem special)
            {
                special.Grade += "!";
            }

            var again = await context.Api.UpdateAsync<Item>(args.Id, c => c.Set(i => i.Name, "Again"), cancellationToken: cancellationToken);
            observed.Captured.AddRange([updated.Value.Item, inserted.Value, again.Value.Item]);
            context.AfterCommit(_ =>
            {
                observed.Values.Add($"callback {updated.Value.Item.CostPrice} {inserted.Value.CostPrice}");
                return ValueTask.CompletedTask;
            });
            return again.Value.Item;
        }
    }

    // Inserts an item a validator rejects after the step set its value, and records what the body's item holds then.
    private sealed class InsertRejected(Observed observed) : IAction<NoArgs, NoResult>
    {
        public async ValueTask<ApiResult<NoResult>> InvokeAsync(NoArgs args, ActionContext context, CancellationToken cancellationToken)
        {
            var item = new Item { Name = "stepped reject", CostPrice = CallerCost };
            var inserted = await context.Api.InsertAsync(item, cancellationToken);
            observed.Values.Add($"body rejected {item.CostPrice}");
            return ApiResult<NoResult>.Failure(inserted.Problem!);
        }
    }

    private sealed class Special : IAction<IdArgs, SpecialItem>
    {
        public async ValueTask<ApiResult<SpecialItem>> InvokeAsync(IdArgs args, ActionContext context, CancellationToken cancellationToken)
            => await context.Db.Set<SpecialItem>().SingleAsync(i => i.Id == args.Id, cancellationToken);
    }

    private sealed class Rename(Observed observed) : IBoundAction<Item, NoArgs, Item>
    {
        public ValueTask<ApiResult<Item>> InvokeAsync(Item entity, NoArgs args, ActionContext context, CancellationToken cancellationToken)
        {
            observed.Values.Add($"Rename {Describe(entity)}");
            entity.Name += "!";
            return ValueTask.FromResult<ApiResult<Item>>(entity);
        }
    }
}
