using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Shop;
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
        Assert.Null(result.Problem);
        Assert.Equal(["Nail"], Stored());
        Assert.NotEqual(0, Assert.IsType<Product>(result.Item).Id);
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
        Assert.Equal(["before", "validate", "around-in", "around-out", "after", "committed"], _recorder.Events);
    }

    [Fact]
    public async Task Before_can_change_the_item()
    {
        await Insert(p => p.BeforeInsert<RenameBefore>());
        Assert.Equal(["Nail!"], Stored());
    }

    [Fact]
    public async Task Validate_sees_before_changes()
    {
        var result = await Insert(p => p.BeforeInsert<NegativePriceBefore>().Validate<PriceValidator>());
        Assert.Equal(ProblemKind.Invalid, result.Problem!.Kind);
        Assert.Empty(Stored());
    }

    [Fact]
    public async Task Before_rejection_stops_everything()
    {
        var result = await Insert(p => p
            .BeforeInsert<RejectBefore>()
            .AfterInsert<RecAfter>()
            .AfterInsertCommitted<RecCommitted>());
        Assert.NotNull(result.Problem);
        Assert.Null(result.Item);
        Assert.Empty(Stored());
        Assert.Empty(_recorder.Events);
    }

    [Fact]
    public async Task After_has_generated_key()
    {
        await Insert(p => p.AfterInsert<IdRecordingAfter>());
        Assert.Equal(["id-set"], _recorder.Events);
    }

    [Fact]
    public async Task After_rejection_rolls_back()
    {
        var result = await Insert(p => p.AfterInsert<RejectAfter>().AfterInsertCommitted<RecCommitted>());
        Assert.Equal(ProblemKind.Conflict, result.Problem!.Kind);
        Assert.Empty(Stored());
        Assert.Empty(_recorder.Events);
    }

    [Fact]
    public async Task After_exception_rolls_back()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Insert(p => p.AfterInsert<ThrowAfter>()));
        Assert.Empty(Stored());
    }

    [Fact]
    public async Task After_may_stage_more_changes()
    {
        var result = await Insert(p => p.AfterInsert<CopyAfter>());
        Assert.Null(result.Problem);
        Assert.Equal(["Nail", "Nail-copy"], Stored());
    }

    [Fact]
    public async Task Committed_failure_does_not_change_result()
    {
        var result = await Insert(p => p
            .AfterInsertCommitted<ACommittedThrows>()
            .AfterInsertCommitted<BCommittedRecords>());
        Assert.Null(result.Problem);
        Assert.Equal(["Nail"], Stored());
        Assert.Equal(["second-committed"], _recorder.Events);
    }

    [Fact]
    public async Task Wrapper_can_replace_staging()
    {
        var result = await Insert(p => p.AroundInsert<SkipAround>());
        Assert.Null(result.Problem);
        Assert.Empty(Stored());
    }

    [Fact]
    public async Task Order_wins_over_name()
    {
        await Insert(p => p.BeforeInsert<AFirst>().BeforeInsert<ZFirst>(order: -10));
        Assert.Equal(["ZFirst", "AFirst"], _recorder.Events);
    }

    [Fact]
    public async Task Ties_break_on_type_name()
    {
        await Insert(p => p.BeforeInsert<B>().BeforeInsert<A>());
        Assert.Equal(["A", "B"], _recorder.Events);
    }

    [Fact]
    public async Task Lower_order_wrapper_is_outer()
    {
        await Insert(p => p.AroundInsert<Inner>().AroundInsert<Outer>(order: -1));
        Assert.Equal(["Outer-in", "Inner-in", "Inner-out", "Outer-out"], _recorder.Events);
    }

    [Fact]
    public async Task Denied_insert_is_forbidden()
    {
        var result = await Insert(p => p.Authorize<DenyInsert>().BeforeInsert<RecBefore>());
        Assert.Equal(ProblemKind.Forbidden, result.Problem!.Kind);
        Assert.Empty(Stored());
        Assert.Empty(_recorder.Events);
    }

    [Fact]
    public async Task Wrong_item_type_is_invalid()
    {
        var result = await Insert(_ => { }, new Category { Name = "Nope" });
        Assert.Equal(ProblemKind.Invalid, result.Problem!.Kind);
    }

    [Fact]
    public async Task Unknown_set_is_not_found()
    {
        var result = await Insert(_ => { }, set: "Nope");
        Assert.Equal(ProblemKind.NotFound, result.Problem!.Kind);
    }

    [Fact]
    public async Task Unresolvable_committed_hook_does_not_change_result()
    {
        var result = await Insert(p => p
            .AfterInsertCommitted<ACommittedUnresolvable>()
            .AfterInsertCommitted<BCommittedRecords>());
        Assert.Null(result.Problem);
        Assert.Equal(["Nail"], Stored());
        Assert.Equal(["second-committed"], _recorder.Events);
    }

    [Fact]
    public async Task Retry_does_not_reuse_generated_key()
    {
        var result = await Insert(
            p => p.BeforeInsert<IdRecordingBefore>().AfterInsert<FailOnceAfter>(),
            retrying: true);
        Assert.Null(result.Problem);
        Assert.Equal(["before-id:0", "failed", "before-id:0"], _recorder.Events);
        Assert.Equal(["Nail"], Stored());
    }

    [Fact]
    public async Task Items_are_shared_across_hooks_of_one_operation()
    {
        await Insert(p => p.Authorize<ItemSettingAuthorizer>().BeforeInsert<ItemReadingBefore>());
        Assert.Equal(["item:hello"], _recorder.Events);
    }

    private string[] Stored()
    {
        using var context = _db.NewContext();
        return [.. context.Products.Where(p => p.Name.StartsWith("Nail")).Select(p => p.Name).AsEnumerable().Order()];
    }

    private async Task<WriteResult> Insert(
        Action<EntityBuilder<Product>> configure,
        object? item = null,
        string set = "Products",
        bool retrying = false)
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
        return await new ApiPipeline(model).InsertAsync(set, item, operation, TestContext.Current.CancellationToken);
    }
}
