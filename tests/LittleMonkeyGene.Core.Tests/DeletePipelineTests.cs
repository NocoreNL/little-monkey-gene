using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Ledger;
using LittleMonkeyGene.Core.Tests.Shop;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

public sealed class DeletePipelineTests : IDisposable
{
    private const int Hammer = 1;
    private const int Drill = 3;

    private readonly ShopDb _db = ShopDb.CreateSeeded();
    private readonly LedgerDb _ledger = LedgerDb.CreateSeeded();
    private readonly Recorder _recorder = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _db.Dispose();
        _ledger.Dispose();
    }

    [Fact]
    public async Task Delete_without_hooks_removes()
    {
        var result = await Delete(_ => { }, Hammer);

        result.Problem.Should().BeNull();
        result.Item.Should().BeOfType<Product>().Which.Name.Should().Be("Hammer");
        result.Token.Should().BeNull();
        Exists(Hammer).Should().BeFalse();
    }

    [Fact]
    public async Task Stages_run_in_order()
    {
        await Delete(
            p => p.AfterDeleteCommitted<DelCommitted>().AfterDelete<DelAfter>().AroundDelete<DelAround>().BeforeDelete<DelBefore>(),
            Hammer);

        _recorder.Events.Should().Equal(["before", "around-in", "around-out", "after", "committed"]);
        Exists(Hammer).Should().BeFalse();
    }

    [Fact]
    public async Task Before_sees_the_loaded_values_and_no_changes()
    {
        await Delete(p => p.BeforeDelete<OriginalRecordingBeforeDelete>(), Hammer);

        _recorder.Events.Should().Equal(["original:Hammer", "changed:0"]);
    }

    [Fact]
    public async Task Before_rejection_keeps_the_row()
    {
        var result = await Delete(p => p.BeforeDelete<RejectBeforeDelete>().AfterDelete<DelAfter>(), Hammer);

        result.Problem!.Kind.Should().Be(ProblemKind.Conflict);
        result.Item.Should().BeNull();
        Exists(Hammer).Should().BeTrue();
        _recorder.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task After_rejection_rolls_back()
    {
        var result = await Delete(p => p.AfterDelete<RejectAfterDelete>().AfterDeleteCommitted<DelCommitted>(), Hammer);

        result.Problem!.Kind.Should().Be(ProblemKind.Conflict);
        Exists(Hammer).Should().BeTrue();
        _recorder.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task Soft_delete_wrapper_keeps_the_row_and_saves_the_flag()
    {
        var result = await Delete(
            p => p.AroundDelete<SoftDeleteAround>().AfterDelete<DelAfter>().AfterDeleteCommitted<DelCommitted>(),
            Hammer);

        result.Problem.Should().BeNull();
        _recorder.Events.Should().Equal(["after", "committed"]);
        result.Item.Should().BeOfType<Product>().Which.Discontinued.Should().BeTrue();
        using var context = _db.NewContext(logged: false);
        context.Products.Single(p => p.Id == Hammer).Discontinued.Should().BeTrue();
    }

    [Fact]
    public async Task Hidden_row_is_not_found()
    {
        var result = await Delete(p => p.BaseFilter<ITenantOwned, TenantFilter>(), Drill);

        result.Problem.Should().Be(new Problem(ProblemKind.NotFound, "There is no Products with key 3."));
        Exists(Drill).Should().BeTrue();
    }

    [Fact]
    public async Task Denied_delete_is_forbidden()
    {
        var result = await Delete(p => p.Authorize<DenyDelete>().BeforeDelete<DelBefore>(), Hammer);

        result.Problem!.Kind.Should().Be(ProblemKind.Forbidden);
        Exists(Hammer).Should().BeTrue();
        _recorder.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task Row_still_referenced_is_a_conflict()
    {
        var model = new ApiModelBuilder().Entity<Branch>("Branches", _ => { }).Build();
        await using var provider = new ServiceCollection().BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await using var context = _ledger.NewContext();
        var operation = new OperationScope(scope.ServiceProvider, context, new ClaimsPrincipal());

        var result = await TestWrites.DeleteAsync(model.FindEntity(typeof(Branch))!, 1, null, operation, null, Ct);

        result.Problem.Should().Be(new Problem(
            ProblemKind.Conflict,
            "The change conflicts with data the database holds, such as a duplicate key or a row that still refers to this one."));
        context.ChangeTracker.HasChanges().Should().BeFalse();
        await using var check = _ledger.NewContext();
        (await check.Branches.AnyAsync(b => b.Id == 1, Ct)).Should().BeTrue();
    }

    private bool Exists(int id)
    {
        using var context = _db.NewContext(logged: false);
        return context.Products.Any(p => p.Id == id);
    }

    private async Task<WriteResult> Delete(Action<EntityBuilder<Product>> configure, object key)
    {
        var model = new ApiModelBuilder()
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", configure)
            .Build();
        await using var provider = Services().BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await using var context = _db.NewContext();
        var operation = new OperationScope(scope.ServiceProvider, context, new ClaimsPrincipal());
        return await TestWrites.DeleteAsync(model.FindEntity(typeof(Product))!, key, null, operation, null, Ct);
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
}
