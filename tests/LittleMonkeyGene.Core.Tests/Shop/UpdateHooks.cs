namespace LittleMonkeyGene.Core.Tests.Shop;

public sealed class UpdBefore(Recorder recorder) : IBeforeUpdate<Product>
{
    public ValueTask<HookResult> BeforeUpdate(Product item, WriteContext<Product> context)
    {
        recorder.Events.Add("before");
        return HookResult.Continue;
    }
}

public sealed class UpdAround(Recorder recorder) : IAroundUpdate<Product>
{
    public ValueTask<HookResult> AroundUpdate(Product item, WriteContext<Product> context, WriteStep next)
    {
        return Run();

        async ValueTask<HookResult> Run()
        {
            recorder.Events.Add("around-in");
            var result = await next();
            recorder.Events.Add("around-out");
            return result;
        }
    }
}

public sealed class UpdAfter(Recorder recorder) : IAfterUpdate<Product>
{
    public ValueTask<HookResult> AfterUpdate(Product item, WriteContext<Product> context)
    {
        recorder.Events.Add("after");
        return HookResult.Continue;
    }
}

public sealed class UpdCommitted(Recorder recorder) : IAfterUpdateCommitted<Product>
{
    public ValueTask AfterUpdateCommitted(Product item, WriteContext<Product> context)
    {
        recorder.Events.Add("committed");
        return ValueTask.CompletedTask;
    }
}

public sealed class OriginalRecordingBefore(Recorder recorder) : IBeforeUpdate<Product>
{
    public ValueTask<HookResult> BeforeUpdate(Product item, WriteContext<Product> context)
    {
        recorder.Events.Add($"original:{context.OriginalValues!["Price"]}");
        recorder.Events.Add($"changed:{string.Join(",", context.ChangedProperties)}");
        return HookResult.Continue;
    }
}

public sealed class NegativePriceBeforeUpdate : IBeforeUpdate<Product>
{
    public ValueTask<HookResult> BeforeUpdate(Product item, WriteContext<Product> context)
    {
        item.Price = -1;
        return HookResult.Continue;
    }
}

public sealed class RejectBeforeUpdate : IBeforeUpdate<Product>
{
    public ValueTask<HookResult> BeforeUpdate(Product item, WriteContext<Product> context)
        => HookResult.Reject(ProblemKind.Invalid, "No");
}

public sealed class RejectAfterUpdate : IAfterUpdate<Product>
{
    public ValueTask<HookResult> AfterUpdate(Product item, WriteContext<Product> context)
        => HookResult.Reject(ProblemKind.Conflict, "Too late");
}

public sealed class ThrowAfterUpdate : IAfterUpdate<Product>
{
    public ValueTask<HookResult> AfterUpdate(Product item, WriteContext<Product> context)
        => throw new InvalidOperationException("after failed");
}

public sealed class CategoryAddingAfterUpdate : IAfterUpdate<Product>
{
    public ValueTask<HookResult> AfterUpdate(Product item, WriteContext<Product> context)
    {
        context.Set<Category>().Add(new Category { Name = "Added" });
        return HookResult.Continue;
    }
}

public sealed class ACommittedUpdateThrows : IAfterUpdateCommitted<Product>
{
    public ValueTask AfterUpdateCommitted(Product item, WriteContext<Product> context)
        => throw new InvalidOperationException("side effect failed");
}

public sealed class BCommittedUpdateRecords(Recorder recorder) : IAfterUpdateCommitted<Product>
{
    public ValueTask AfterUpdateCommitted(Product item, WriteContext<Product> context)
    {
        recorder.Events.Add("second-committed");
        return ValueTask.CompletedTask;
    }
}

public sealed class SkipAroundUpdate : IAroundUpdate<Product>
{
    public ValueTask<HookResult> AroundUpdate(Product item, WriteContext<Product> context, WriteStep next)
        => HookResult.Continue;
}

public sealed class CategoryAddingSkipAroundUpdate : IAroundUpdate<Product>
{
    public ValueTask<HookResult> AroundUpdate(Product item, WriteContext<Product> context, WriteStep next)
    {
        context.Set<Category>().Add(new Category { Name = "Added" });
        return HookResult.Continue;
    }
}

public sealed class FailOnceBeforeUpdate(Recorder recorder) : IBeforeUpdate<Product>
{
    public ValueTask<HookResult> BeforeUpdate(Product item, WriteContext<Product> context)
    {
        recorder.Events.Add("before");
        if (!recorder.Events.Contains("failed"))
        {
            recorder.Events.Add("failed");
            throw new TransientTestException();
        }

        return HookResult.Continue;
    }
}

public sealed class DenyUpdate : IAuthorize<Product>
{
    public ValueTask<HookResult> Authorize(AuthorizeContext context)
        => context.Operation == Operation.Update
            ? HookResult.Reject(ProblemKind.Forbidden, "No updates")
            : HookResult.Continue;
}

public sealed class OperationRecordingBefore(Recorder recorder) : IBeforeUpdate<Product>
{
    public ValueTask<HookResult> BeforeUpdate(Product item, WriteContext<Product> context)
    {
        recorder.Operations.Add(context.Operation);
        return HookResult.Continue;
    }
}
