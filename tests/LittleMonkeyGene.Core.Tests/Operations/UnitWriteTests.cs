using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Shop;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests.Operations;

public sealed class UnitWriteTests : IDisposable
{
    private const int Hammer = 1;
    private const int Drill = 3;

    private readonly ShopDb _db = ShopDb.CreateSeeded();
    private readonly Recorder _recorder = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task Pending_direct_change_is_flushed_and_not_in_the_hooks_change_set()
    {
        await using var unit = await Open(p => p.BeforeUpdate<ChangeRecordingBefore>());
        unit.Context.Categories.Single().Name = "Hand tools";
        unit.Context.Products.Single(p => p.Id == Hammer).Price = 11;

        var result = await unit.Update(Hammer, c => c.Set(p => p.Name, "Claw hammer"));

        result.Problem.Should().BeNull();
        _recorder.Events.Should().Equal(["changed:Name"]);
        unit.Context.Categories.AsNoTracking().Single().Name.Should().Be("Hand tools");
        var hammer = unit.Context.Products.AsNoTracking().Single(p => p.Id == Hammer);
        hammer.Name.Should().Be("Claw hammer");
        hammer.Price.Should().Be(11);
        unit.Work.Failed.Should().BeFalse();
    }

    [Fact]
    public async Task Locate_refusal_is_ordinary()
    {
        await using var unit = await Open(p => p.BaseFilter<ITenantOwned, TenantFilter>());

        var result = await unit.Update(Drill, c => c.Set(p => p.Price, 31));

        result.Problem!.Kind.Should().Be(ProblemKind.NotFound);
        unit.Work.Failed.Should().BeFalse();
        unit.Work.FailedProblem.Should().BeNull();
    }

    [Fact]
    public async Task Authorizer_denial_is_ordinary()
    {
        await using var unit = await Open(p => p.Authorize<DenyUpdate>().BeforeUpdate<UpdBefore>());

        var result = await unit.Update(Hammer, c => c.Set(p => p.Price, 11));

        result.Problem!.Kind.Should().Be(ProblemKind.Forbidden);
        unit.Work.Failed.Should().BeFalse();
        _recorder.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task Before_hook_rejection_fails_the_unit()
    {
        await using var unit = await Open(p => p.BeforeUpdate<RejectBeforeUpdate>());

        var result = await unit.Update(Hammer, c => c.Set(p => p.Price, 11));

        result.Problem!.Kind.Should().Be(ProblemKind.Invalid);
        unit.Work.Failed.Should().BeTrue();
        unit.Work.FailedProblem.Should().BeSameAs(result.Problem);
    }

    [Fact]
    public async Task Validator_rejection_fails_the_unit()
    {
        await using var unit = await Open(p => p.Validate<PriceValidator>());

        var result = await unit.Update(Hammer, c => c.Set(p => p.Price, -1));

        result.Problem!.Kind.Should().Be(ProblemKind.Invalid);
        unit.Work.Failed.Should().BeTrue();
        unit.Work.FailedProblem.Should().BeSameAs(result.Problem);
    }

    [Fact]
    public async Task Rejected_update_is_not_saved_by_the_next_write()
    {
        await using var unit = await Open(p => p.BeforeUpdate<RejectHammerBefore>());
        var hammer = unit.Context.Products.Single(p => p.Id == Hammer);

        var rejected = await unit.Update(Hammer, c => c.Set(p => p.Price, 11));
        var next = await unit.Update(Drill, c => c.Set(p => p.Price, 31));

        rejected.Problem!.Kind.Should().Be(ProblemKind.Invalid);
        next.Problem.Should().BeNull();
        hammer.Price.Should().Be(10);
        unit.Context.Entry(hammer).State.Should().Be(EntityState.Unchanged);
        unit.Context.Products.AsNoTracking().Single(p => p.Id == Hammer).Price.Should().Be(10);
        unit.Context.Products.AsNoTracking().Single(p => p.Id == Drill).Price.Should().Be(31);
    }

    [Fact]
    public async Task Write_whose_hook_throws_is_not_saved_by_the_next_write()
    {
        await using var unit = await Open(p => p.BeforeUpdate<ThrowHammerBefore>());

        var thrown = () => unit.Update(Hammer, c => c.Set(p => p.Price, 11));
        await thrown.Should().ThrowAsync<InvalidOperationException>().WithMessage("Hammer hook failed");
        var next = await unit.Update(Drill, c => c.Set(p => p.Price, 31));

        next.Problem.Should().BeNull();
        unit.Work.PoisonedBy.Should().BeNull();
        unit.Context.Products.AsNoTracking().Single(p => p.Id == Hammer).Price.Should().Be(10);
    }

    [Fact]
    public async Task Rejected_insert_staged_by_its_wrapper_is_not_saved_by_the_next_write()
    {
        await using var unit = await Open(p => p.AroundInsert<RejectAfterNextAround>());

        var rejected = await unit.Insert(new Product { Name = "Nail", Price = 1, TenantId = 1, CategoryId = 1 });
        var next = await unit.Update(Hammer, c => c.Set(p => p.Price, 11));

        rejected.Problem!.Kind.Should().Be(ProblemKind.Conflict);
        next.Problem.Should().BeNull();
        unit.Context.ChangeTracker.Entries<Product>().Should().NotContain(e => e.Entity.Name == "Nail");
        unit.Context.Products.AsNoTracking().Select(p => p.Name).ToList().Should().NotContain("Nail");
        unit.Context.Products.AsNoTracking().Single(p => p.Id == Hammer).Price.Should().Be(11);
    }

    [Fact]
    public async Task Failed_flush_poisons_the_unit_with_the_pending_direct_changes()
    {
        await using var unit = await Open(_ => { });
        unit.Context.Categories.Add(new Category { Id = 1, Name = "Tools" });

        var flush = () => unit.Update(Hammer, c => c.Set(p => p.Price, 11));

        await flush.Should().ThrowAsync<DbUpdateException>();
        var next = () => unit.Update(Hammer, c => c.Set(p => p.Price, 12));
        await next.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("The unit of work of operation Restock cannot be used after a failed save of the pending direct changes.");
    }

    [Fact]
    public async Task After_step_rejection_fails_the_unit()
    {
        await using var unit = await Open(p => p.AfterUpdate<RejectAfterUpdate>());

        var result = await unit.Update(Hammer, c => c.Set(p => p.Price, 11));

        result.Problem!.Kind.Should().Be(ProblemKind.Conflict);
        unit.Work.Failed.Should().BeTrue();
        unit.Work.FailedProblem.Should().BeSameAs(result.Problem);
    }

    [Fact]
    public async Task Save_exception_poisons_and_rethrows()
    {
        await using var unit = await Open(_ => { });

        // Category 1 exists: the insert's save violates the primary key.
        var insert = () => unit.Insert(new Category { Id = 1, Name = "Tools" });

        await insert.Should().ThrowAsync<DbUpdateException>();
        unit.Work.PoisonedBy.Should().Be("Categories");
        unit.Work.PoisonedWith.Should().BeAssignableTo<DbUpdateException>();
        var next = () => unit.Update(Hammer, c => c.Set(p => p.Price, 11));
        await next.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("The unit of work of operation Restock cannot be used after a failed save of Categories.");
    }

    [Fact]
    public async Task After_commit_hooks_are_queued_not_run()
    {
        await using var unit = await Open(p => p.AfterUpdateCommitted<UpdCommitted>());

        var result = await unit.Update(Hammer, c => c.Set(p => p.Price, 11));

        result.Problem.Should().BeNull();
        _recorder.Events.Should().BeEmpty();
        unit.Work.AfterCommit.Should().ContainSingle();

        await unit.Work.AfterCommit[0](null);
        _recorder.Events.Should().Equal(["committed"]);
    }

    [Fact]
    public void Reset_attempt_clears_the_queue_and_the_flags()
    {
        var work = new UnitOfWork("Restock");
        work.Fail(new Problem(ProblemKind.Invalid, "No"));
        work.Poison("Products", new InvalidOperationException("Failed"));
        work.AfterCommit.Add(_ => Task.CompletedTask);

        work.ResetAttempt();

        work.Failed.Should().BeFalse();
        work.FailedProblem.Should().BeNull();
        work.PoisonedBy.Should().BeNull();
        work.PoisonedWith.Should().BeNull();
        work.AfterCommit.Should().BeEmpty();
        work.ThrowIfPoisoned();
    }

    [Fact]
    public void The_first_failure_is_kept()
    {
        var work = new UnitOfWork("Restock");
        var first = new Problem(ProblemKind.Invalid, "First");

        work.Fail(first);
        work.Fail(new Problem(ProblemKind.Conflict, "Second"));

        work.FailedProblem.Should().BeSameAs(first);
    }

    private async Task<OpenUnit> Open(Action<EntityBuilder<Product>> configure)
    {
        var model = new ApiModelBuilder()
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", configure)
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton(_recorder);
        services.AddSingleton<ICurrentTenant>(new FixedTenant(1));
        services.AddScoped<ChangeRecordingBefore>();
        services.AddScoped<RejectBeforeUpdate>();
        services.AddScoped<RejectAfterUpdate>();
        services.AddScoped<UpdBefore>();
        services.AddScoped<UpdCommitted>();
        services.AddScoped<DenyUpdate>();
        services.AddScoped<TenantFilter>();
        services.AddScoped<PriceValidator>();
        services.AddScoped<RejectHammerBefore>();
        services.AddScoped<ThrowHammerBefore>();
        services.AddScoped<RejectAfterNextAround>();
        var provider = services.BuildServiceProvider();
        var scope = provider.CreateAsyncScope();
        var context = _db.NewContext();
        var transaction = await context.Database.BeginTransactionAsync(Ct);
        var work = new UnitOfWork("Restock");
        var operation = new OperationScope(scope.ServiceProvider, context, new ClaimsPrincipal()) { Unit = work };
        return new OpenUnit(model, provider, scope, context, transaction, work, operation);
    }

    private sealed class OpenUnit(
        ApiModel model,
        ServiceProvider provider,
        AsyncServiceScope scope,
        ShopContext context,
        IDbContextTransaction transaction,
        UnitOfWork work,
        OperationScope operation) : IAsyncDisposable
    {
        public ShopContext Context => context;

        public UnitOfWork Work => work;

        public Task<WriteResult> Update(object key, Action<Changes<Product>> changes)
        {
            var list = new Changes<Product>();
            changes(list);
            return TestWrites.UpdateAsync(model.FindEntity(typeof(Product))!, key, list.List, null, operation, null, Ct);
        }

        public Task<WriteResult> Insert(object item)
            => TestWrites.InsertAsync(model.FindEntity(item.GetType())!, item, operation, null, Ct);

        public async ValueTask DisposeAsync()
        {
            await transaction.DisposeAsync();
            await context.DisposeAsync();
            await scope.DisposeAsync();
            await provider.DisposeAsync();
        }
    }

    private sealed class ChangeRecordingBefore(Recorder recorder) : IBeforeUpdate<Product>
    {
        public ValueTask<HookResult> BeforeUpdate(Product item, WriteContext<Product> context)
        {
            recorder.Events.Add($"changed:{string.Join(",", context.ChangedProperties.Order())}");
            return HookResult.Continue;
        }
    }

    private sealed class RejectHammerBefore : IBeforeUpdate<Product>
    {
        public ValueTask<HookResult> BeforeUpdate(Product item, WriteContext<Product> context)
            => item.Id == Hammer ? HookResult.Reject(ProblemKind.Invalid, "Not the hammer") : HookResult.Continue;
    }

    private sealed class ThrowHammerBefore : IBeforeUpdate<Product>
    {
        public ValueTask<HookResult> BeforeUpdate(Product item, WriteContext<Product> context)
            => item.Id == Hammer ? throw new InvalidOperationException("Hammer hook failed") : HookResult.Continue;
    }

    private sealed class RejectAfterNextAround : IAroundInsert<Product>
    {
        public ValueTask<HookResult> AroundInsert(Product item, WriteContext<Product> context, WriteStep next)
        {
            return Run();

            async ValueTask<HookResult> Run()
            {
                await next();
                return HookResult.Reject(ProblemKind.Conflict, "Staged, then refused");
            }
        }
    }
}
