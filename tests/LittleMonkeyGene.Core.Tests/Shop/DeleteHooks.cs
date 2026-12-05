namespace LittleMonkeyGene.Core.Tests.Shop;

public sealed class DelBefore(Recorder recorder) : IBeforeDelete<Product>
{
    public ValueTask<HookResult> BeforeDelete(Product item, WriteContext<Product> context)
    {
        recorder.Events.Add("before");
        return HookResult.Continue;
    }
}

public sealed class DelAround(Recorder recorder) : IAroundDelete<Product>
{
    public ValueTask<HookResult> AroundDelete(Product item, WriteContext<Product> context, WriteStep next)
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

public sealed class DelAfter(Recorder recorder) : IAfterDelete<Product>
{
    public ValueTask<HookResult> AfterDelete(Product item, WriteContext<Product> context)
    {
        recorder.Events.Add("after");
        return HookResult.Continue;
    }
}

public sealed class DelCommitted(Recorder recorder) : IAfterDeleteCommitted<Product>
{
    public ValueTask AfterDeleteCommitted(Product item, WriteContext<Product> context)
    {
        recorder.Events.Add("committed");
        return ValueTask.CompletedTask;
    }
}

public sealed class RejectBeforeDelete : IBeforeDelete<Product>
{
    public ValueTask<HookResult> BeforeDelete(Product item, WriteContext<Product> context)
        => HookResult.Reject(ProblemKind.Conflict, "Keep it");
}

public sealed class RejectAfterDelete : IAfterDelete<Product>
{
    public ValueTask<HookResult> AfterDelete(Product item, WriteContext<Product> context)
        => HookResult.Reject(ProblemKind.Conflict, "Too late");
}

public sealed class SoftDeleteAround : IAroundDelete<Product>
{
    public ValueTask<HookResult> AroundDelete(Product item, WriteContext<Product> context, WriteStep next)
    {
        item.Discontinued = true;
        return HookResult.Continue;
    }
}

public sealed class DenyDelete : IAuthorize<Product>
{
    public ValueTask<HookResult> Authorize(AuthorizeContext context)
        => context.Operation == Operation.Delete
            ? HookResult.Reject(ProblemKind.Forbidden, "No deletes")
            : HookResult.Continue;
}

public sealed class OriginalRecordingBeforeDelete(Recorder recorder) : IBeforeDelete<Product>
{
    public ValueTask<HookResult> BeforeDelete(Product item, WriteContext<Product> context)
    {
        recorder.Events.Add($"original:{context.OriginalValues?["Name"]}");
        recorder.Events.Add($"changed:{context.ChangedProperties.Count}");
        return HookResult.Continue;
    }
}
