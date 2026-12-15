using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Sales;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests.Operations;

/// <summary>
/// The writes an operation makes through its API: an action's are part of its unit, reach a nested-only set the
/// in-process caller cannot, and a function cannot write. <c>OrderLines</c> is nested-only here.
/// </summary>
public sealed class ActionApiWriteTests : IDisposable
{
    private const int EmptyOrder = 4;

    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity([new Claim("sub", "user")], "test"));

    private readonly SalesDb _db = SalesDb.CreateSeeded();
    private readonly Script _script = new();
    private ServiceProvider? _provider;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ApiCaller<SalesContext> Caller
        => (_provider ??= Build()).GetRequiredService<IApi<SalesContext>>().For(User).With(new Tenant(1));

    public void Dispose()
    {
        _provider?.Dispose();
        _db.Dispose();
    }

    [Fact]
    public async Task Replace_through_the_action_api_is_saved_with_the_action()
    {
        _script.Body = async (ctx, ct) =>
        {
            var replaced = await ctx.Api.ReplaceAsync(new Order { Id = EmptyOrder, Status = OrderStatus.Closed }, cancellationToken: ct);
            return Answer(replaced.Problem);
        };

        _script.Fail = true;
        var failed = await Run();
        var afterFailure = await StoredStatus(EmptyOrder);
        _script.Fail = false;
        var saved = await Run();

        failed.Problem!.Message.Should().Be("Body refused");
        afterFailure.Should().Be(OrderStatus.Open);
        saved.Problem.Should().BeNull();
        (await StoredStatus(EmptyOrder)).Should().Be(OrderStatus.Closed);
    }

    [Fact]
    public async Task Delete_through_the_action_api_is_saved_with_the_action()
    {
        _script.Body = async (ctx, ct) =>
        {
            var deleted = await ctx.Api.DeleteAsync<Order>(EmptyOrder, cancellationToken: ct);
            return Answer(deleted.Problem);
        };

        _script.Fail = true;
        var failed = await Run();
        var afterFailure = await OrderExists(EmptyOrder);
        _script.Fail = false;
        var saved = await Run();

        failed.Problem!.Message.Should().Be("Body refused");
        afterFailure.Should().BeTrue();
        saved.Problem.Should().BeNull();
        (await OrderExists(EmptyOrder)).Should().BeFalse();
    }

    [Fact]
    public async Task Action_api_writes_a_nested_only_set()
    {
        _script.Body = async (ctx, ct) =>
        {
            var inserted = await ctx.Api.InsertAsync(NewLine(9, "Nail"), ct);
            return Answer(inserted.Problem);
        };

        var throughAction = await Run();
        var throughCaller = await Caller.InsertAsync(NewLine(10, "Screw"), Ct);

        throughAction.Problem.Should().BeNull();
        throughCaller.Problem!.Kind.Should().Be(ProblemKind.NotFound);
        throughCaller.Problem.Message.Should().Be("There is no entity set of OrderLine.");
        await using var check = _db.NewContext();
        (await check.OrderLines.SingleAsync(l => l.Id == 9, Ct)).ProductName.Should().Be("Nail");
        (await check.OrderLines.AnyAsync(l => l.Id == 10, Ct)).Should().BeFalse();
    }

    [Fact]
    public async Task Write_through_the_api_inside_a_function_throws()
    {
        var call = () => Caller.InvokeOperationAsync<int>("WritingFunction", null, null, null, NoArgs.Value, Ct);

        await call.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("Writes through the API are not available inside this operation.");
        await using var check = _db.NewContext();
        (await check.OrderLines.AnyAsync(l => l.Id == 9, Ct)).Should().BeFalse();
    }

    private static OrderLine NewLine(int id, string name)
        => new() { Id = id, OrderId = 1, ProductName = name, Quantity = 1, TenantId = 1 };

    private static ApiResult<NoResult> Answer(Problem? problem)
        => problem is null ? ApiResult<NoResult>.Success(NoResult.Value) : ApiResult<NoResult>.Failure(problem);

    private Task<ApiResult<NoResult>> Run()
        => Caller.InvokeOperationAsync<NoResult>("Scripted", null, null, null, NoArgs.Value, Ct);

    private async Task<OrderStatus> StoredStatus(int id)
    {
        await using var check = _db.NewContext();
        return (await check.Orders.SingleAsync(o => o.Id == id, Ct)).Status;
    }

    private async Task<bool> OrderExists(int id)
    {
        await using var check = _db.NewContext();
        return await check.Orders.AnyAsync(o => o.Id == id, Ct);
    }

    private ServiceProvider Build()
    {
        var services = new ServiceCollection();
        services.AddDbContext<SalesContext>(o => _db.Database.Use(o));
        services.AddScoped<CurrentTenant>();
        services.AddScoped<TenantFilter>();
        services.AddScoped<TenantContext>();
        services.AddScoped<Scripted>();
        services.AddScoped<WritingFunction>();
        services.AddSingleton(_script);
        services.AddSingleton(SalesModel.Build(extra: b => b
            .CallerContext<Tenant, TenantContext>()
            .Action<Scripted, NoArgs, NoResult>("Scripted")
            .AsyncFunction<WritingFunction, NoArgs, int>("WritingFunction")
            .Configure(static r => new ApiConfiguration<SalesContext>(r).NestedOnly(db => db.OrderLines))));
        services.AddInProcessApi<SalesContext>();
        return services.BuildServiceProvider();
    }

    /// <summary>
    /// The body of <see cref="Scripted"/>, set by each test; with <see cref="Fail"/> the action fails after its body.
    /// </summary>
    private sealed class Script
    {
        public Func<ActionContext, CancellationToken, Task<ApiResult<NoResult>>> Body { get; set; }
            = (_, _) => Task.FromResult(ApiResult<NoResult>.Success(NoResult.Value));

        public bool Fail { get; set; }
    }

    private sealed class Scripted(Script script) : IAction<NoArgs, NoResult>
    {
        public async ValueTask<ApiResult<NoResult>> InvokeAsync(NoArgs args, ActionContext context, CancellationToken cancellationToken)
        {
            var result = await script.Body(context, cancellationToken);
            return result.IsSuccess && script.Fail
                ? ApiResult<NoResult>.Failure(new Problem(ProblemKind.Invalid, "Body refused"))
                : result;
        }
    }

    /// <summary>
    /// A function that reaches for the writes its API does not offer, through the action API its caller implements.
    /// </summary>
    private sealed class WritingFunction : IAsyncFunction<NoArgs, int>
    {
        public async ValueTask<int> InvokeAsync(NoArgs args, FunctionContext context, CancellationToken cancellationToken)
        {
            var api = (IActionApi)context.Api;
            await api.InsertAsync(NewLine(9, "Nail"), cancellationToken);
            return 0;
        }
    }
}
