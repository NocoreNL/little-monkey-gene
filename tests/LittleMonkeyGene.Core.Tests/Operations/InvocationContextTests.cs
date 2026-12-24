using System.Linq.Expressions;
using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Shop;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests.Operations;

public sealed class InvocationContextTests : IDisposable
{
    private readonly ShopDb _db = ShopDb.CreateSeeded();
    private readonly InvocationLog _log = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task Outside_an_operation_every_context_has_no_invocation()
    {
        await Run(invocation: null);

        _log.Read.Should().NotBeEmpty().And.OnlyContain(i => i == null);
        _log.Write.Should().NotBeEmpty().And.OnlyContain(i => i == null);
        _log.Authorize.Should().NotBeEmpty().And.OnlyContain(i => i == null);
    }

    [Fact]
    public async Task Scope_invocation_reaches_read_write_and_authorize_contexts()
    {
        await Run(new Invocation(typeof(SampleOp), "SampleOp"));

        foreach (var seen in _log.Read.Concat(_log.Write).Concat(_log.Authorize))
        {
            seen.Should().NotBeNull();
            seen!.Name.Should().Be("SampleOp");
            seen.Is<SampleOp>().Should().BeTrue();
            seen.Is<OtherOp>().Should().BeFalse();
        }

        _log.Read.Should().NotBeEmpty();
        _log.Write.Should().NotBeEmpty();
        _log.Authorize.Should().NotBeEmpty();
    }

    [Fact]
    public void Invocation_cannot_be_set_from_outside_core()
        => typeof(HookContext).GetProperty("Invocation")!.SetMethod!.IsAssembly.Should().BeTrue();

    private async Task Run(Invocation? invocation)
    {
        var model = new ApiModelBuilder()
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", p => p
                .Filter<RecordingFilter>()
                .Authorize<RecordingAuthorizer>()
                .BeforeUpdate<RecordingBeforeUpdate>())
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton(_log);
        services.AddScoped<RecordingFilter>();
        services.AddScoped<RecordingAuthorizer>();
        services.AddScoped<RecordingBeforeUpdate>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await using var context = _db.NewContext();
        var operationScope = new OperationScope(scope.ServiceProvider, context, new ClaimsPrincipal());
        if (invocation is not null)
        {
            operationScope = operationScope with { Invocation = invocation };
        }

        var binding = model.FindEntity<Product>()!;
        (await binding.AuthorizeAsync(Operation.Read, operationScope, Ct)).Should().BeNull();
        await binding.FilteredAsync(EntityBinding<Product>.Query(context), [], Operation.Read, operationScope, Ct);
        var changes = new Changes<Product>();
        changes.Set(p => p.Price, 11);
        var result = await TestWrites.UpdateAsync(binding, 1, changes.List, null, operationScope, null, Ct);
        result.Problem.Should().BeNull();
    }

    private sealed class InvocationLog
    {
        public List<Invocation?> Read { get; } = [];

        public List<Invocation?> Write { get; } = [];

        public List<Invocation?> Authorize { get; } = [];
    }

    private sealed class RecordingFilter(InvocationLog log) : IFilter<Product>
    {
        public Expression<Func<Product, bool>> Filter(ReadContext context)
        {
            log.Read.Add(context.Invocation);
            return p => true;
        }
    }

    private sealed class RecordingAuthorizer(InvocationLog log) : IAuthorize<Product>
    {
        public ValueTask<HookResult> Authorize(AuthorizeContext context)
        {
            log.Authorize.Add(context.Invocation);
            return HookResult.Continue;
        }
    }

    private sealed class RecordingBeforeUpdate(InvocationLog log) : IBeforeUpdate<Product>
    {
        public ValueTask<HookResult> BeforeUpdate(Product item, WriteContext<Product> context)
        {
            log.Write.Add(context.Invocation);
            return HookResult.Continue;
        }
    }

    private sealed class SampleOp;

    private sealed class OtherOp;
}
