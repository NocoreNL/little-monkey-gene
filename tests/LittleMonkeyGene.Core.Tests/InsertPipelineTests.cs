using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Shop;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

public sealed class InsertPipelineTests : IDisposable
{
    private readonly ShopDb _db = ShopDb.CreateSeeded();
    private readonly Recorder _recorder = new();

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task Insert_without_hooks_persists()
    {
        var result = await Insert(_ => { });
        result.Problem.Should().BeNull();
        Stored().Should().Equal(["Nail"]);
        result.Item.Should().BeOfType<Product>().Which.Id.Should().NotBe(0);
    }

    [Fact]
    public async Task Stages_run_in_order()
    {
        await Insert(p => p
            .AfterInsertCommitted<RecCommitted>()
            .AfterInsert<RecAfter>()
            .AroundInsert<RecAround>()
            .Validate<RecValidate>()
            .BeforeInsert<RecBefore>());
        _recorder.Events.Should().Equal(["before", "validate", "around-in", "around-out", "after", "committed"]);
    }

    [Fact]
    public async Task Before_can_change_the_item()
    {
        await Insert(p => p.BeforeInsert<RenameBefore>());
        Stored().Should().Equal(["Nail!"]);
    }

    [Fact]
    public async Task Validate_sees_before_changes()
    {
        var result = await Insert(p => p.BeforeInsert<NegativePriceBefore>().Validate<PriceValidator>());
        result.Problem!.Kind.Should().Be(ProblemKind.Invalid);
        Stored().Should().BeEmpty();
    }

    [Fact]
    public async Task Before_rejection_stops_everything()
    {
        var result = await Insert(p => p
            .BeforeInsert<RejectBefore>()
            .AfterInsert<RecAfter>()
            .AfterInsertCommitted<RecCommitted>());
        result.Problem.Should().NotBeNull();
        result.Item.Should().BeNull();
        Stored().Should().BeEmpty();
        _recorder.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task After_has_generated_key()
    {
        await Insert(p => p.AfterInsert<IdRecordingAfter>());
        _recorder.Events.Should().Equal(["id-set"]);
    }

    [Fact]
    public async Task After_rejection_rolls_back()
    {
        var result = await Insert(p => p.AfterInsert<RejectAfter>().AfterInsertCommitted<RecCommitted>());
        result.Problem!.Kind.Should().Be(ProblemKind.Conflict);
        Stored().Should().BeEmpty();
        _recorder.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task After_exception_rolls_back()
    {
        var insert = () => Insert(p => p.AfterInsert<ThrowAfter>());

        await insert.Should().ThrowAsync<InvalidOperationException>();
        Stored().Should().BeEmpty();
    }

    [Fact]
    public async Task After_may_stage_more_changes()
    {
        var result = await Insert(p => p.AfterInsert<CopyAfter>());
        result.Problem.Should().BeNull();
        Stored().Should().Equal(["Nail", "Nail-copy"]);
    }

    [Fact]
    public async Task Committed_failure_does_not_change_result()
    {
        var result = await Insert(p => p
            .AfterInsertCommitted<ACommittedThrows>()
            .AfterInsertCommitted<BCommittedRecords>());
        result.Problem.Should().BeNull();
        Stored().Should().Equal(["Nail"]);
        _recorder.Events.Should().Equal(["second-committed"]);
    }

    [Fact]
    public async Task Wrapper_can_replace_staging()
    {
        var result = await Insert(p => p.AroundInsert<SkipAround>());
        result.Problem.Should().BeNull();
        Stored().Should().BeEmpty();
    }

    [Fact]
    public async Task Order_wins_over_name()
    {
        await Insert(p => p.BeforeInsert<AFirst>().BeforeInsert<ZFirst>(order: -10));
        _recorder.Events.Should().Equal(["ZFirst", "AFirst"]);
    }

    [Fact]
    public async Task Ties_break_on_type_name()
    {
        await Insert(p => p.BeforeInsert<B>().BeforeInsert<A>());
        _recorder.Events.Should().Equal(["A", "B"]);
    }

    [Fact]
    public async Task Lower_order_wrapper_is_outer()
    {
        await Insert(p => p.AroundInsert<Inner>().AroundInsert<Outer>(order: -1));
        _recorder.Events.Should().Equal(["Outer-in", "Inner-in", "Inner-out", "Outer-out"]);
    }

    [Fact]
    public async Task Denied_insert_is_forbidden()
    {
        var result = await Insert(p => p.Authorize<DenyInsert>().BeforeInsert<RecBefore>());
        result.Problem!.Kind.Should().Be(ProblemKind.Forbidden);
        Stored().Should().BeEmpty();
        _recorder.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task Wrong_item_type_is_invalid()
    {
        var result = await Insert(_ => { }, new Category { Name = "Nope" });
        result.Problem!.Kind.Should().Be(ProblemKind.Invalid);
    }

    [Fact]
    public async Task Item_with_related_entity_is_rejected()
    {
        var tracked = -1;

        var result = await Insert(
            p => p.BeforeInsert<RecBefore>(),
            new Product { Name = "Nail", Price = 1, TenantId = 1, Category = new Category { Name = "Tools" } },
            inspect: c => tracked = c.ChangeTracker.Entries().Count());

        result.Problem!.Kind.Should().Be(ProblemKind.Invalid);
        result.Problem.Message.Should().Be(
            "An item for 'Products' must not carry related entities; set the foreign key instead (navigation 'Category').");
        tracked.Should().Be(0);
        Stored().Should().BeEmpty();
        _recorder.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task Unresolvable_committed_hook_does_not_change_result()
    {
        var result = await Insert(p => p
            .AfterInsertCommitted<ACommittedUnresolvable>()
            .AfterInsertCommitted<BCommittedRecords>());
        result.Problem.Should().BeNull();
        Stored().Should().Equal(["Nail"]);
        _recorder.Events.Should().Equal(["second-committed"]);
    }

    [Fact]
    public async Task Committed_failure_is_logged_through_the_injected_logger()
    {
        var logger = new RecordingLogger();

        var result = await Insert(p => p.AfterInsertCommitted<ACommittedThrows>(), logger: logger);

        result.Problem.Should().BeNull();
        var entry = logger.Entries.Should().ContainSingle().Subject;
        entry.Level.Should().Be(Microsoft.Extensions.Logging.LogLevel.Error);
        entry.Message.Should().Contain(nameof(ACommittedThrows));
        entry.Exception.Should().BeOfType<InvalidOperationException>();
    }

    [Fact]
    public async Task Retry_does_not_reuse_generated_key()
    {
        var result = await Insert(
            p => p.BeforeInsert<IdRecordingBefore>().AfterInsert<FailOnceAfter>(),
            retrying: true);
        result.Problem.Should().BeNull();
        _recorder.Events.Should().Equal(["before-id:0", "failed", "before-id:0"]);
        Stored().Should().Equal(["Nail"]);
    }

    [Fact]
    public async Task Items_are_shared_across_hooks_of_one_operation()
    {
        await Insert(p => p.Authorize<ItemSettingAuthorizer>().BeforeInsert<ItemReadingBefore>());
        _recorder.Events.Should().Equal(["item:hello"]);
    }

    [Fact]
    public async Task Duplicate_key_is_a_conflict()
    {
        var logger = new RecordingLogger();

        var result = await Insert(
            _ => { },
            item: new Product { Id = 1, Name = "Nail", Price = 1, TenantId = 1, CategoryId = 1 },
            logger: logger);

        result.Problem!.Kind.Should().Be(ProblemKind.Conflict);
        result.Problem.Message.Should().Be("The change conflicts with data the database holds, such as a duplicate key or a row that still refers to this one.");
        Stored().Should().BeEmpty();
        var entry = logger.Entries.Should().ContainSingle().Subject;
        entry.Level.Should().Be(Microsoft.Extensions.Logging.LogLevel.Warning);
        entry.Exception.Should().BeAssignableTo<DbUpdateException>();
    }

    [Fact]
    public async Task Concurrency_exception_at_save_is_precondition_failed()
    {
        var result = await Insert(p => p.AroundInsert<ThrowConcurrencyAround>());

        result.Problem!.Kind.Should().Be(ProblemKind.PreconditionFailed);
        result.Problem.Message.Should().Be("The entity was changed by someone else since it was read.");
        Stored().Should().BeEmpty();
    }

    [Fact]
    public async Task Transient_save_failure_is_retried_before_it_becomes_a_problem()
    {
        var logger = new RecordingLogger();

        var result = await Insert(p => p.AroundInsert<FailOnceWithTransientDbUpdateAround>(), retrying: true, logger: logger);

        result.Problem.Should().BeNull();
        _recorder.Events.Should().Equal(["failed"]);
        Stored().Should().Equal(["Nail"]);
        logger.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task Insert_result_carries_the_token()
    {
        using var ledger = Ledger.LedgerDb.CreateSeeded();
        var model = new ApiModelBuilder().Entity<Ledger.Posting>("Postings", _ => { }).Build();
        await using var provider = new ServiceCollection().BuildServiceProvider();
        await using var context = ledger.NewContext();
        var operation = new OperationScope(provider, context, new ClaimsPrincipal());
        var posting = new Ledger.Posting { Id = 10, AccountId = 1, Amount = 5 };
        context.Entry(posting).Property("Stamp").CurrentValue = 42L;

        var result = await model.FindEntity(typeof(Ledger.Posting))!.InsertAsync(posting, operation, null, TestContext.Current.CancellationToken);

        result.Problem.Should().BeNull();
        result.Token.Should().Be(ConcurrencyToken.From([42L]));
    }

    [Fact]
    public async Task Insert_result_has_no_token_without_tokens()
    {
        var result = await Insert(_ => { });
        result.Token.Should().BeNull();
    }

    private string[] Stored()
    {
        using var context = _db.NewContext();
        return [.. context.Products.Where(p => p.Name.StartsWith("Nail")).Select(p => p.Name).AsEnumerable().Order()];
    }

    private async Task<WriteResult> Insert(
        Action<EntityBuilder<Product>> configure,
        object? item = null,
        bool retrying = false,
        RecordingLogger? logger = null,
        Action<ShopContext>? inspect = null)
    {
        var model = new ApiModelBuilder()
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", configure)
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton(_recorder);
        foreach (var hook in typeof(RecBefore).Assembly.GetTypes().Where(t => t.Namespace == typeof(RecBefore).Namespace && t.IsClass && !t.IsAbstract && t.GetInterfaces().Any(i => i.IsGenericType && i.Namespace == "LittleMonkeyGene")))
        {
            if (hook != typeof(MissingService))
            {
                services.AddScoped(hook);
            }
        }

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await using var context = _db.NewContext(retrying: retrying);
        var operation = new OperationScope(scope.ServiceProvider, context, new ClaimsPrincipal());
        item ??= new Product { Name = "Nail", Price = 1, TenantId = 1, CategoryId = 1 };
        var result = await model.FindEntity(typeof(Product))!.InsertAsync(item, operation, logger, TestContext.Current.CancellationToken);
        inspect?.Invoke(context);
        return result;
    }
}
