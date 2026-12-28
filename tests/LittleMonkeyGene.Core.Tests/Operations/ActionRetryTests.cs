using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Shop;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests.Operations;

/// <summary>
/// Actions under an execution strategy that retries: a hook throws <see cref="TransientTestException"/> on its first
/// call, and the whole attempt runs again.
/// </summary>
public sealed class ActionRetryTests : IDisposable
{
    private const int Hammer = 1;
    private const int Saw = 2;

    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity([new Claim("sub", "user")], "test"));

    private readonly ShopDb _shop = ShopDb.CreateSeeded();
    private readonly Recorder _recorder = new();
    private readonly Script _script = new();
    private ServiceProvider? _provider;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _provider?.Dispose();
        _shop.Dispose();
    }

    [Fact]
    public async Task Transient_failure_reruns_the_whole_body()
    {
        var caller = Caller(p => p.BeforeUpdate<TransientOnceOnHammer>());
        _script.Body = async (_, ctx, ct) =>
        {
            var saw = await ctx.Db.Set<Product>().SingleAsync(p => p.Id == Saw, ct);
            saw.Price += 1;
            await ctx.Api.UpdateAsync<Product>(Hammer, c => c.Set(p => p.Price, 9), cancellationToken: ct);
            return ApiResult<NoResult>.Success(NoResult.Value);
        };

        var result = await Invoke(caller, "Scripted", null, null);

        result.IsSuccess.Should().BeTrue();
        _script.Ran.Should().Be(2);
        (await Stored(Saw)).Price.Should().Be(21);
        (await Stored(Hammer)).Price.Should().Be(9);
    }

    [Fact]
    public async Task Retry_relocates_the_target_and_drops_queued_callbacks()
    {
        var caller = Caller(p => p.BeforeUpdate<TransientOnceOnHammer>().AfterUpdateCommitted<NamedCommitted>());
        var targets = new List<Product>();
        _script.Body = async (target, ctx, ct) =>
        {
            targets.Add(target!);
            ctx.AfterCommit(_ =>
            {
                _recorder.Events.Add("callback");
                return ValueTask.CompletedTask;
            });
            await ctx.Api.UpdateAsync<Product>(Saw, c => c.Set(p => p.Price, 21), cancellationToken: ct);
            await ctx.Api.UpdateAsync<Product>(Hammer, c => c.Set(p => p.Price, 9), cancellationToken: ct);
            return ApiResult<NoResult>.Success(NoResult.Value);
        };

        var result = await Invoke(caller, "BoundScripted", typeof(Product), Hammer);

        result.IsSuccess.Should().BeTrue();
        _recorder.Events.Should().Equal("transient", "AfterUpdateCommitted:Saw", "AfterUpdateCommitted:Hammer", "callback");
        targets.Should().HaveCount(2);
        ReferenceEquals(targets[0], targets[1]).Should().BeFalse();
    }

    [Fact]
    public async Task Generated_keys_are_reset_on_retry()
    {
        var caller = Caller(p => p.BeforeUpdate<TransientOnceOnHammer>().BeforeInsert<IdRecordingBefore>());

        // One instance across the attempts: the key the rolled-back attempt gave it must not be inserted again.
        var nail = new Product { Name = "Nail", Price = 1, TenantId = 1, CategoryId = 1 };
        _script.Body = async (_, ctx, ct) =>
        {
            var inserted = await ctx.Api.InsertAsync(nail, ct);
            inserted.IsSuccess.Should().BeTrue();
            await ctx.Api.UpdateAsync<Product>(Hammer, c => c.Set(p => p.Price, 9), cancellationToken: ct);
            return ApiResult<NoResult>.Success(NoResult.Value);
        };

        var result = await Invoke(caller, "Scripted", null, null);

        result.IsSuccess.Should().BeTrue();
        _script.Ran.Should().Be(2);
        _recorder.Events.Where(e => e.StartsWith("before-id:", StringComparison.Ordinal)).Should().Equal("before-id:0", "before-id:0");
        await using var context = _shop.NewContext();
        (await context.Products.Where(p => p.Name == "Nail").ToListAsync(Ct)).Should().ContainSingle()
            .Which.Id.Should().Be(nail.Id);
    }

    [Fact]
    public async Task Generated_keys_of_a_new_instance_per_attempt_give_one_row()
    {
        var caller = Caller(p => p.BeforeUpdate<TransientOnceOnHammer>());
        _script.Body = async (_, ctx, ct) =>
        {
            await ctx.Api.InsertAsync(new Product { Name = "Nail", Price = 1, TenantId = 1, CategoryId = 1 }, ct);
            await ctx.Api.UpdateAsync<Product>(Hammer, c => c.Set(p => p.Price, 9), cancellationToken: ct);
            return ApiResult<NoResult>.Success(NoResult.Value);
        };

        var result = await Invoke(caller, "Scripted", null, null);

        result.IsSuccess.Should().BeTrue();
        await using var context = _shop.NewContext();
        (await context.Products.CountAsync(p => p.Name == "Nail", Ct)).Should().Be(1);
    }

    private static Task<ApiResult<OperationOutcome>> Invoke(ApiCaller<ShopContext> caller, string name, Type? boundType, object? key)
    {
        var api = (IOperationCaller)caller;
        return api.InvokeAsync(new OperationCall(api.Model.FindOperation(name, boundType)!, NoArgs.Value) { Key = key }, Ct);
    }

    private async Task<Product> Stored(int id)
    {
        await using var context = _shop.NewContext();
        return await context.Products.SingleAsync(p => p.Id == id, Ct);
    }

    private ApiCaller<ShopContext> Caller(Action<EntityBuilder<Product>> product)
    {
        var model = ApiModelBuilder.For<ShopContext>()
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", product)
            .Action<Scripted, NoArgs, NoResult>("Scripted")
            .BoundAction<BoundScripted, Product, NoArgs, NoResult>("BoundScripted")
            .Build();

        var services = new ServiceCollection();
        services.AddScoped(_ => _shop.NewContext(retrying: true));
        services.AddScoped<TransientOnceOnHammer>();
        services.AddScoped<NamedCommitted>();
        services.AddScoped<IdRecordingBefore>();
        services.AddScoped<Scripted>();
        services.AddScoped<BoundScripted>();
        services.AddSingleton(_recorder);
        services.AddSingleton(_script);
        services.AddTestModel<ShopContext>(model);
        services.AddInProcessApi<ShopContext>();
        _provider = services.BuildServiceProvider();
        return _provider.GetRequiredService<IApi<ShopContext>>().For(User);
    }

    private sealed class Script
    {
        public Func<Product?, ActionContext, CancellationToken, Task<ApiResult<NoResult>>> Body { get; set; }
            = (_, _, _) => Task.FromResult(ApiResult<NoResult>.Success(NoResult.Value));

        public int Ran { get; set; }
    }

    private sealed class Scripted(Script script) : IAction<NoArgs, NoResult>
    {
        public async ValueTask<ApiResult<NoResult>> InvokeAsync(NoArgs args, ActionContext context, CancellationToken cancellationToken)
        {
            script.Ran++;
            return await script.Body(null, context, cancellationToken);
        }
    }

    private sealed class BoundScripted(Script script) : IBoundAction<Product, NoArgs, NoResult>
    {
        public async ValueTask<ApiResult<NoResult>> InvokeAsync(Product entity, NoArgs args, ActionContext context, CancellationToken cancellationToken)
        {
            script.Ran++;
            return await script.Body(entity, context, cancellationToken);
        }
    }

    /// <summary>
    /// Throws a transient failure the first time Hammer is updated.
    /// </summary>
    private sealed class TransientOnceOnHammer(Recorder recorder) : IBeforeUpdate<Product>
    {
        public ValueTask<HookResult> BeforeUpdate(Product item, WriteContext<Product> context)
        {
            if (item.Id == Hammer && !recorder.Events.Contains("transient"))
            {
                recorder.Events.Add("transient");
                throw new TransientTestException();
            }

            return HookResult.Continue;
        }
    }

    private sealed class NamedCommitted(Recorder recorder) : IAfterUpdateCommitted<Product>
    {
        public ValueTask AfterUpdateCommitted(Product item, WriteContext<Product> context)
        {
            recorder.Events.Add($"AfterUpdateCommitted:{item.Name}");
            return ValueTask.CompletedTask;
        }
    }
}
