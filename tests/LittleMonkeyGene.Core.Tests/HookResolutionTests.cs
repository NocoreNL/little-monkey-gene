using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Shop;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene.Core.Tests;

/// <summary>
/// When the hooks of a write are constructed, and what a hook registered against a base type sees on a retried
/// attempt. Each test records construction and calls in one per-test <see cref="Recorder"/>, for a direct registration
/// and for the same hook registered through a <c>Base</c> method.
/// </summary>
public sealed class HookResolutionTests : IDisposable
{
    private const int Hammer = 1;

    private readonly ShopDb _db = ShopDb.CreateSeeded();
    private readonly Recorder _recorder = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _db.Dispose();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_rejecting_before_step_stops_the_resolution_of_the_ones_after_it(bool viaBase)
    {
        var model = Model(viaBase
            ? p => p.BaseBeforeInsert<IAuditable, BaseRejectingBefore>().BaseBeforeInsert<IAuditable, BaseSecondBefore>(order: 1)
            : p => p.BeforeInsert<DirectRejectingBefore>().BeforeInsert<DirectSecondBefore>(order: 1));

        var result = await Run(model, (b, s) => TestWrites.InsertAsync(b, NewProduct("Nail"), s, null, Ct), typeof(DirectRejectingBefore), typeof(DirectSecondBefore), typeof(BaseRejectingBefore), typeof(BaseSecondBefore));

        result.Problem.Should().NotBeNull();
        _recorder.Events.Should().Equal("A..ctor", "A.BeforeInsert");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_rejecting_validator_stops_the_resolution_of_the_ones_after_it(bool viaBase)
    {
        var model = Model(viaBase
            ? p => p.BaseValidate<IAuditable, BaseRejectingValidator>().BaseValidate<IAuditable, BaseSecondValidator>(order: 1)
            : p => p.Validate<DirectRejectingValidator>().Validate<DirectSecondValidator>(order: 1));

        var result = await Run(model, (b, s) => TestWrites.InsertAsync(b, NewProduct("Nail"), s, null, Ct), typeof(DirectRejectingValidator), typeof(DirectSecondValidator), typeof(BaseRejectingValidator), typeof(BaseSecondValidator));

        result.Problem.Should().NotBeNull();
        _recorder.Events.Should().Equal("A..ctor", "A.Validate");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Every_wrapper_is_resolved_before_the_outermost_runs(bool viaBase)
    {
        var model = Model(viaBase
            ? p => p.BaseAroundUpdate<IAuditable, BaseWrapperA>().BaseAroundUpdate<IAuditable, BaseWrapperB>(order: 1)
            : p => p.AroundUpdate<DirectWrapperA>().AroundUpdate<DirectWrapperB>(order: 1));
        var changes = new Changes<Product>().Set(p => p.Price, 11).List;

        var result = await Run(model, (b, s) => TestWrites.UpdateAsync(b, Hammer, changes, null, s, null, Ct), typeof(DirectWrapperA), typeof(DirectWrapperB), typeof(BaseWrapperA), typeof(BaseWrapperB));

        result.Problem.Should().BeNull();
        _recorder.Events.Should().Equal("A..ctor", "B..ctor", "A.Around", "B.Around");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_committed_hook_that_throws_is_logged_with_its_class_name_and_the_next_one_runs(bool viaBase)
    {
        var model = Model(viaBase
            ? p => p.BaseAfterInsertCommitted<IAuditable, Throwing>().BaseAfterInsertCommitted<IAuditable, Recording>(order: 1)
            : p => p.AfterInsertCommitted<DirectThrowing>().AfterInsertCommitted<DirectRecording>(order: 1));
        var logger = new RecordingLogger();

        var result = await Run(model, (b, s) => TestWrites.InsertAsync(b, NewProduct("Nail"), s, logger, Ct), typeof(Throwing), typeof(Recording), typeof(DirectThrowing), typeof(DirectRecording));

        result.Problem.Should().BeNull();
        var failure = logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error).Which;
        failure.Message.Should().Contain(viaBase ? "Throwing" : "DirectThrowing");
        _recorder.Events.Should().Equal(viaBase ? "Recording.AfterInsertCommitted" : "DirectRecording.AfterInsertCommitted");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_committed_hook_that_cannot_be_constructed_is_logged_and_skipped(bool viaBase)
    {
        var model = Model(viaBase
            ? p => p.BaseAfterInsertCommitted<IAuditable, BaseThrowingConstructor>().BaseAfterInsertCommitted<IAuditable, Recording>(order: 1)
            : p => p.AfterInsertCommitted<ThrowingConstructor>().AfterInsertCommitted<DirectRecording>(order: 1));
        var logger = new RecordingLogger();

        var result = await Run(model, (b, s) => TestWrites.InsertAsync(b, NewProduct("Nail"), s, logger, Ct), typeof(ThrowingConstructor), typeof(DirectRecording), typeof(BaseThrowingConstructor), typeof(Recording));

        result.Problem.Should().BeNull();
        var failure = logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error).Which;
        failure.Message.Should().Contain(viaBase ? "BaseThrowingConstructor" : "ThrowingConstructor");
        _recorder.Events.Should().Equal(viaBase ? "Recording.AfterInsertCommitted" : "DirectRecording.AfterInsertCommitted");
    }

    [Fact]
    public async Task A_base_hook_sees_the_changes_of_the_current_attempt()
    {
        var changedSets = new List<IReadOnlySet<string>>();
        var model = Model(p => p
            .BaseBeforeUpdate<IAuditable, ChangeCapture>()
            .BeforeUpdate<FailOnceBeforeUpdate>(order: 1));
        var changes = new Changes<Product>().Set(p => p.Price, 11).List;

        var result = await Run(
            model,
            (b, s) => TestWrites.UpdateAsync(b, Hammer, changes, null, s, null, Ct),
            [typeof(ChangeCapture), typeof(FailOnceBeforeUpdate)],
            retrying: true,
            configure: services => services.AddSingleton(changedSets));

        result.Problem.Should().BeNull();
        _recorder.Events.Should().Equal("before", "failed", "before");
        changedSets.Should().HaveCount(2);
        changedSets[0].Should().BeEquivalentTo(["Price"]);
        changedSets[1].Should().BeEquivalentTo(["Price"]);
        changedSets[1].Should().NotBeSameAs(changedSets[0]);
    }

    private static Product NewProduct(string name) => new() { Name = name, Price = 1, TenantId = 1, CategoryId = 1 };

    private static ApiModel Model(Action<EntityBuilder<Product>> products)
        => new ApiModelBuilder().Entity<Product>("Products", products).Build();

    private Task<WriteResult> Run(ApiModel model, Func<EntityBinding, OperationScope, Task<WriteResult>> write, params Type[] hooks)
        => Run(model, write, hooks, retrying: false, configure: null);

    private async Task<WriteResult> Run(
        ApiModel model,
        Func<EntityBinding, OperationScope, Task<WriteResult>> write,
        Type[] hooks,
        bool retrying,
        Action<IServiceCollection>? configure)
    {
        var services = new ServiceCollection();
        services.AddSingleton(_recorder);
        configure?.Invoke(services);
        foreach (var hook in hooks)
        {
            services.AddScoped(hook);
        }

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await using var context = _db.NewContext(retrying: retrying);
        var operation = new OperationScope(scope.ServiceProvider, context, new ClaimsPrincipal());
        return await write(model.FindEntity(typeof(Product))!, operation);
    }

    private sealed class DirectRejectingBefore : IBeforeInsert<Product>
    {
        private readonly Recorder _recorder;

        public DirectRejectingBefore(Recorder recorder)
        {
            _recorder = recorder;
            recorder.Events.Add("A..ctor");
        }

        public ValueTask<HookResult> BeforeInsert(Product item, WriteContext<Product> context)
        {
            _recorder.Events.Add("A.BeforeInsert");
            return HookResult.Reject(ProblemKind.Invalid, "A rejects.");
        }
    }

    private sealed class DirectSecondBefore : IBeforeInsert<Product>
    {
        public DirectSecondBefore(Recorder recorder) => recorder.Events.Add("B..ctor");

        public ValueTask<HookResult> BeforeInsert(Product item, WriteContext<Product> context) => HookResult.Continue;
    }

    private sealed class BaseRejectingBefore : IBeforeInsert<IAuditable>
    {
        private readonly Recorder _recorder;

        public BaseRejectingBefore(Recorder recorder)
        {
            _recorder = recorder;
            recorder.Events.Add("A..ctor");
        }

        public ValueTask<HookResult> BeforeInsert(IAuditable item, WriteContext<IAuditable> context)
        {
            _recorder.Events.Add("A.BeforeInsert");
            return HookResult.Reject(ProblemKind.Invalid, "A rejects.");
        }
    }

    private sealed class BaseSecondBefore : IBeforeInsert<IAuditable>
    {
        public BaseSecondBefore(Recorder recorder) => recorder.Events.Add("B..ctor");

        public ValueTask<HookResult> BeforeInsert(IAuditable item, WriteContext<IAuditable> context) => HookResult.Continue;
    }

    private sealed class DirectRejectingValidator : IValidate<Product>
    {
        private readonly Recorder _recorder;

        public DirectRejectingValidator(Recorder recorder)
        {
            _recorder = recorder;
            recorder.Events.Add("A..ctor");
        }

        public ValueTask<HookResult> Validate(Product item, WriteContext<Product> context)
        {
            _recorder.Events.Add("A.Validate");
            return HookResult.Reject(ProblemKind.Invalid, "A rejects.");
        }
    }

    private sealed class DirectSecondValidator : IValidate<Product>
    {
        public DirectSecondValidator(Recorder recorder) => recorder.Events.Add("B..ctor");

        public ValueTask<HookResult> Validate(Product item, WriteContext<Product> context) => HookResult.Continue;
    }

    private sealed class BaseRejectingValidator : IValidate<IAuditable>
    {
        private readonly Recorder _recorder;

        public BaseRejectingValidator(Recorder recorder)
        {
            _recorder = recorder;
            recorder.Events.Add("A..ctor");
        }

        public ValueTask<HookResult> Validate(IAuditable item, WriteContext<IAuditable> context)
        {
            _recorder.Events.Add("A.Validate");
            return HookResult.Reject(ProblemKind.Invalid, "A rejects.");
        }
    }

    private sealed class BaseSecondValidator : IValidate<IAuditable>
    {
        public BaseSecondValidator(Recorder recorder) => recorder.Events.Add("B..ctor");

        public ValueTask<HookResult> Validate(IAuditable item, WriteContext<IAuditable> context) => HookResult.Continue;
    }

    private sealed class DirectWrapperA : IAroundUpdate<Product>
    {
        private readonly Recorder _recorder;

        public DirectWrapperA(Recorder recorder)
        {
            _recorder = recorder;
            recorder.Events.Add("A..ctor");
        }

        public ValueTask<HookResult> AroundUpdate(Product item, WriteContext<Product> context, WriteStep next)
        {
            _recorder.Events.Add("A.Around");
            return next();
        }
    }

    private sealed class DirectWrapperB : IAroundUpdate<Product>
    {
        private readonly Recorder _recorder;

        public DirectWrapperB(Recorder recorder)
        {
            _recorder = recorder;
            recorder.Events.Add("B..ctor");
        }

        public ValueTask<HookResult> AroundUpdate(Product item, WriteContext<Product> context, WriteStep next)
        {
            _recorder.Events.Add("B.Around");
            return next();
        }
    }

    private sealed class BaseWrapperA : IAroundUpdate<IAuditable>
    {
        private readonly Recorder _recorder;

        public BaseWrapperA(Recorder recorder)
        {
            _recorder = recorder;
            recorder.Events.Add("A..ctor");
        }

        public ValueTask<HookResult> AroundUpdate(IAuditable item, WriteContext<IAuditable> context, WriteStep next)
        {
            _recorder.Events.Add("A.Around");
            return next();
        }
    }

    private sealed class BaseWrapperB : IAroundUpdate<IAuditable>
    {
        private readonly Recorder _recorder;

        public BaseWrapperB(Recorder recorder)
        {
            _recorder = recorder;
            recorder.Events.Add("B..ctor");
        }

        public ValueTask<HookResult> AroundUpdate(IAuditable item, WriteContext<IAuditable> context, WriteStep next)
        {
            _recorder.Events.Add("B.Around");
            return next();
        }
    }

    private sealed class Throwing : IAfterInsertCommitted<IAuditable>
    {
        public ValueTask AfterInsertCommitted(IAuditable item, WriteContext<IAuditable> context)
            => throw new InvalidOperationException("The hook fails.");
    }

    private sealed class DirectThrowing : IAfterInsertCommitted<Product>
    {
        public ValueTask AfterInsertCommitted(Product item, WriteContext<Product> context)
            => throw new InvalidOperationException("The hook fails.");
    }

    private sealed class BaseThrowingConstructor : IAfterInsertCommitted<IAuditable>
    {
        public BaseThrowingConstructor() => throw new InvalidOperationException("The hook cannot be constructed.");

        public ValueTask AfterInsertCommitted(IAuditable item, WriteContext<IAuditable> context) => ValueTask.CompletedTask;
    }

    private sealed class Recording(Recorder recorder) : IAfterInsertCommitted<IAuditable>
    {
        public ValueTask AfterInsertCommitted(IAuditable item, WriteContext<IAuditable> context)
        {
            recorder.Events.Add("Recording.AfterInsertCommitted");
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ThrowingConstructor : IAfterInsertCommitted<Product>
    {
        public ThrowingConstructor() => throw new InvalidOperationException("The hook cannot be constructed.");

        public ValueTask AfterInsertCommitted(Product item, WriteContext<Product> context) => ValueTask.CompletedTask;
    }

    private sealed class DirectRecording(Recorder recorder) : IAfterInsertCommitted<Product>
    {
        public ValueTask AfterInsertCommitted(Product item, WriteContext<Product> context)
        {
            recorder.Events.Add("DirectRecording.AfterInsertCommitted");
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ChangeCapture(List<IReadOnlySet<string>> sets) : IBeforeUpdate<IAuditable>
    {
        public ValueTask<HookResult> BeforeUpdate(IAuditable item, WriteContext<IAuditable> context)
        {
            sets.Add(context.ChangedProperties);
            return HookResult.Continue;
        }
    }
}
