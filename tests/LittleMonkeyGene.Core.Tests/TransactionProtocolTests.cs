using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Shop;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

/// <summary>
/// Pins how often a write and an action authorize across execution-strategy retries, and where each refuses pending
/// changes: a write before any authorizer, an action after its operation authorizer.
/// </summary>
public sealed class TransactionProtocolTests : IDisposable
{
    private const int Hammer = 1;
    private const string ActionName = "Scripted";

    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity([new Claim("sub", "user")], "test"));

    private readonly ShopDb _shop = ShopDb.CreateSeeded();
    private readonly Recorder _recorder = new();
    private ServiceProvider? _provider;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ScriptHolder Script => _provider!.GetRequiredService<ScriptHolder>();

    public void Dispose()
    {
        _provider?.Dispose();
        _shop.Dispose();
    }

    [Fact]
    public async Task A_standalone_write_retried_by_the_strategy_authorizes_once()
    {
        var model = Model(p => p.Authorize<RecordingProductAuthorizer>().BeforeInsert<TransientOnceBeforeInsert>().AfterInsertCommitted<RecordingInsertCommitted>());
        await using var scope = Scope();
        await using var context = _shop.NewContext(retrying: true);
        var operation = new OperationScope(scope.ServiceProvider, context, new ClaimsPrincipal());

        var result = await TestWrites.InsertAsync(
            model.FindEntity<Product>()!,
            new Product { Name = "Nail", Price = 1, TenantId = 1, CategoryId = 1 },
            operation,
            null,
            Ct);

        result.Problem.Should().BeNull();
        _recorder.Events.Count(e => e == "authorize").Should().Be(1);
        _recorder.Events.Count(e => e == "transient").Should().Be(1);
        _recorder.Events.Count(e => e == "committed").Should().Be(1);
    }

    [Fact]
    public async Task A_standalone_update_retried_by_the_strategy_authorizes_once()
    {
        var model = Model(p => p.Authorize<RecordingProductAuthorizer>().BeforeUpdate<FailOnceBeforeUpdate>().AfterUpdateCommitted<UpdCommitted>());
        await using var scope = Scope();
        await using var context = _shop.NewContext(retrying: true);
        var operation = new OperationScope(scope.ServiceProvider, context, new ClaimsPrincipal());
        var changes = new Changes<Product>();
        changes.Set(p => p.Price, 11);

        var result = await TestWrites.UpdateAsync(model.FindEntity<Product>()!, Hammer, changes.List, null, operation, null, Ct);

        result.Problem.Should().BeNull();
        _recorder.Events.Count(e => e == "authorize").Should().Be(1);
        _recorder.Events.Count(e => e == "failed").Should().Be(1);
        _recorder.Events.Count(e => e == "committed").Should().Be(1);
    }

    [Fact]
    public async Task An_action_retried_by_the_strategy_authorizes_its_operation_once()
    {
        var caller = Caller(p => p.BeforeUpdate<FailOnceBeforeUpdate>(), out _);
        var ran = 0;

        // The action's own write is what fails transiently on its first attempt.
        Script.Body = async (ctx, ct) =>
        {
            ran++;
            await ctx.Api.UpdateAsync<Product>(Hammer, c => c.Set(p => p.Price, 9), cancellationToken: ct);
            return ApiResult<NoResult>.Success(NoResult.Value);
        };

        var result = await Invoke(caller);

        result.IsSuccess.Should().BeTrue();
        ran.Should().Be(2);
        _recorder.Events.Count(e => e == "operation-authorize").Should().Be(1);
    }

    [Fact]
    public async Task A_write_refused_for_pending_changes_runs_no_authorizer()
    {
        var model = Model(p => p.Authorize<RecordingProductAuthorizer>());
        await using var scope = Scope();
        await using var context = _shop.NewContext();
        context.Products.Single(p => p.Id == 2).Price = 99;
        var operation = new OperationScope(scope.ServiceProvider, context, new ClaimsPrincipal());
        var changes = new Changes<Product>();
        changes.Set(p => p.Price, 11);

        var update = () => TestWrites.UpdateAsync(model.FindEntity<Product>()!, Hammer, changes.List, null, operation, null, Ct);

        (await update.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*pending changes*");
        _recorder.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task An_action_refused_for_pending_changes_has_already_authorized()
    {
        var caller = Caller(_ => { }, out var context);
        var ran = 0;
        Script.Body = (_, _) =>
        {
            ran++;
            return Task.FromResult(ApiResult<NoResult>.Success(NoResult.Value));
        };
        context.Products.Single(p => p.Id == Hammer).Price = 11;

        var call = () => Invoke(caller);

        await call.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage($"The DbContext has pending changes. Save or discard them before invoking the action {ActionName}.");
        ran.Should().Be(0);
        _recorder.Events.Should().Equal("operation-authorize");
    }

    [Fact]
    public async Task A_successful_write_keeps_host_changes_auto_detect_did_not_see()
    {
        var model = Model(_ => { });
        await using var scope = Scope();
        await using var context = _shop.NewContext();
        var loaded = context.Products.Single(p => p.Id == 2);
        context.ChangeTracker.AutoDetectChangesEnabled = false;
        loaded.Price = 99;
        var operation = new OperationScope(scope.ServiceProvider, context, new ClaimsPrincipal());

        var result = await TestWrites.InsertAsync(
            model.FindEntity<Product>()!,
            new Product { Name = "Nail", Price = 1, TenantId = 1, CategoryId = 1 },
            operation,
            null,
            Ct);

        result.Problem.Should().BeNull();
        context.ChangeTracker.DetectChanges();
        context.Entry(loaded).State.Should().Be(EntityState.Modified);
        context.Entry(loaded).Property(p => p.Price).CurrentValue.Should().Be(99);
    }

    [Fact]
    public async Task A_successful_action_keeps_host_changes_auto_detect_did_not_see()
    {
        var caller = Caller(_ => { }, out var context);
        var loaded = context.Products.Single(p => p.Id == 2);
        context.ChangeTracker.AutoDetectChangesEnabled = false;
        loaded.Price = 99;

        var result = await Invoke(caller);

        result.IsSuccess.Should().BeTrue();
        context.ChangeTracker.DetectChanges();
        context.Entry(loaded).State.Should().Be(EntityState.Modified);
        context.Entry(loaded).Property(p => p.Price).CurrentValue.Should().Be(99);
    }

    [Fact]
    public async Task A_write_hands_its_entity_back_only_after_an_action_its_committed_hook_invokes_has_returned()
    {
        // Discontinued is hidden, so leaving the context detaches the written entity: the observable of its leave.
        var caller = Caller(
            p => p.AfterInsertCommitted<ReenteringInsertCommitted>(),
            out var context,
            api => api.Hide<Product>(p => p.Discontinued));
        Script.Body = (ctx, _) =>
        {
            _recorder.Events.Add("action body");
            ctx.AfterCommit(_ =>
            {
                _recorder.Events.Add("action committed");
                return ValueTask.CompletedTask;
            });
            return Task.FromResult(ApiResult<NoResult>.Success(NoResult.Value));
        };
        Script.Reenter = async () => (await Invoke(caller)).IsSuccess.Should().BeTrue();

        var result = await caller.InsertAsync(new Product { Name = "Nail", Price = 1, TenantId = 1, CategoryId = 1 }, Ct);

        result.IsSuccess.Should().BeTrue();
        _recorder.Events.Should().Equal(
            "write committed",
            "operation-authorize",
            "action body",
            "action committed",
            "write committed after the action, Unchanged");
        context.Entry(Script.Written!).State.Should().Be(EntityState.Detached);
    }

    private static Task<ApiResult<OperationOutcome>> Invoke(ApiCaller<ShopContext> caller)
    {
        var api = (IOperationCaller)caller;
        return api.InvokeAsync(new OperationCall(api.Model.FindOperation(ActionName, null)!, NoArgs.Value), Ct);
    }

    private static ApiModel Model(Action<EntityBuilder<Product>> product)
        => new ApiModelBuilder()
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", product)
            .Build();

    private AsyncServiceScope Scope()
    {
        var services = new ServiceCollection();
        AddHooks(services);
        _provider = services.BuildServiceProvider();
        return _provider.CreateAsyncScope();
    }

    private ApiCaller<ShopContext> Caller(
        Action<EntityBuilder<Product>> product,
        out ShopContext context,
        Func<ApiConfiguration<ShopContext>, ApiConfiguration<ShopContext>>? configure = null)
    {
        var model = ApiModelBuilder.For<ShopContext>()
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", product)
            .Action<Scripted, NoArgs, NoResult>(ActionName, o => o.Authorize<RecordingOperationAuthorizer>())
            .Configure(r => (configure ?? (static api => api))(new ApiConfiguration<ShopContext>(r)))
            .Build();

        var services = new ServiceCollection();
        AddHooks(services);
        services.AddScoped(_ => _shop.NewContext(retrying: true));
        services.AddScoped<Scripted>();
        services.AddSingleton(new ScriptHolder());
        services.AddTestModel<ShopContext>(model);
        _provider = services.BuildServiceProvider();
        var scope = _provider.CreateScope();
        context = scope.ServiceProvider.GetRequiredService<ShopContext>();
        return RequestCallers.Create<ShopContext>(scope.ServiceProvider, model, User, [], null);
    }

    private void AddHooks(ServiceCollection services)
    {
        services.AddSingleton(_recorder);
        services.AddScoped<RecordingProductAuthorizer>();
        services.AddScoped<RecordingOperationAuthorizer>();
        services.AddScoped<TransientOnceBeforeInsert>();
        services.AddScoped<RecordingInsertCommitted>();
        services.AddScoped<FailOnceBeforeUpdate>();
        services.AddScoped<UpdCommitted>();
        services.AddScoped<ReenteringInsertCommitted>();
    }

    private sealed class ScriptHolder
    {
        public Func<ActionContext, CancellationToken, Task<ApiResult<NoResult>>> Body { get; set; }
            = (_, _) => Task.FromResult(ApiResult<NoResult>.Success(NoResult.Value));

        public Func<Task> Reenter { get; set; } = () => Task.CompletedTask;

        public Product? Written { get; set; }
    }

    private sealed class Scripted(ScriptHolder script) : IAction<NoArgs, NoResult>
    {
        public async ValueTask<ApiResult<NoResult>> InvokeAsync(NoArgs args, ActionContext context, CancellationToken cancellationToken)
            => await script.Body(context, cancellationToken);
    }

    private sealed class RecordingProductAuthorizer(Recorder recorder) : IAuthorize<Product>
    {
        public ValueTask<HookResult> Authorize(AuthorizeContext context)
        {
            recorder.Events.Add("authorize");
            return HookResult.Continue;
        }
    }

    private sealed class RecordingOperationAuthorizer(Recorder recorder) : IAuthorize<Scripted>
    {
        public ValueTask<HookResult> Authorize(AuthorizeContext context)
        {
            recorder.Events.Add("operation-authorize");
            return HookResult.Continue;
        }
    }

    private sealed class TransientOnceBeforeInsert(Recorder recorder) : IBeforeInsert<Product>
    {
        public ValueTask<HookResult> BeforeInsert(Product item, WriteContext<Product> context)
        {
            if (!recorder.Events.Contains("transient"))
            {
                recorder.Events.Add("transient");
                throw new TransientTestException();
            }

            return HookResult.Continue;
        }
    }

    private sealed class RecordingInsertCommitted(Recorder recorder) : IAfterInsertCommitted<Product>
    {
        public ValueTask AfterInsertCommitted(Product item, WriteContext<Product> context)
        {
            recorder.Events.Add("committed");
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ReenteringInsertCommitted(Recorder recorder, ScriptHolder script) : IAfterInsertCommitted<Product>
    {
        public async ValueTask AfterInsertCommitted(Product item, WriteContext<Product> context)
        {
            recorder.Events.Add("write committed");
            script.Written = item;
            await script.Reenter();
            recorder.Events.Add($"write committed after the action, {context.DbContext.Entry(item).State}");
        }
    }
}
