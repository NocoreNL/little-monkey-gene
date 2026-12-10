namespace LittleMonkeyGene.Core.Tests.Shop;

public sealed class AuditStamp(Recorder recorder) : IBeforeInsert<IAuditable>
{
    public ValueTask<HookResult> BeforeInsert(IAuditable item, WriteContext<IAuditable> context)
    {
        recorder.Events.Add($"audit:{context.EntityType.Name}:{item.Name}");
        item.Name += "*";
        return HookResult.Continue;
    }
}

public sealed class NameRequired : IValidate<IAuditable>
{
    public ValueTask<HookResult> Validate(IAuditable item, WriteContext<IAuditable> context)
        => string.IsNullOrWhiteSpace(item.Name)
            ? HookResult.Reject(ProblemKind.Invalid, $"A {context.EntityType.Name} needs a name.")
            : HookResult.Continue;
}

public sealed class SoftDelete(Recorder recorder) : IAroundDelete<ISoftDeletable>
{
    public ValueTask<HookResult> AroundDelete(ISoftDeletable item, WriteContext<ISoftDeletable> context, WriteStep next)
    {
        recorder.Events.Add("soft-delete");
        item.Discontinued = true;
        return HookResult.Continue;
    }
}

public sealed class AuditCommittedUpdate(Recorder recorder) : IAfterUpdateCommitted<IAuditable>
{
    public ValueTask AfterUpdateCommitted(IAuditable item, WriteContext<IAuditable> context)
    {
        recorder.Events.Add($"audit-committed:{item.Name}:transaction={context.DbContext.Database.CurrentTransaction is not null}");
        return ValueTask.CompletedTask;
    }
}

public sealed class AllowProducts(Recorder recorder) : IAuthorize<Product>
{
    public ValueTask<HookResult> Authorize(AuthorizeContext context)
    {
        recorder.Events.Add("allow");
        return HookResult.Continue;
    }
}

public sealed class DenyTenantDeletes(Recorder recorder) : IAuthorize<ITenantOwned>
{
    public ValueTask<HookResult> Authorize(AuthorizeContext context)
    {
        recorder.Events.Add($"deny:{context.EntityType.Name}");
        return context.Operation == Operation.Delete
            ? HookResult.Reject(ProblemKind.Forbidden, "Tenant-owned rows are never deleted.")
            : HookResult.Continue;
    }
}

/// <summary>
/// Keeps the context a direct hook receives, for a base hook to compare its view with.
/// </summary>
public sealed class DirectContextKeeper : IBeforeUpdate<Product>
{
    public ValueTask<HookResult> BeforeUpdate(Product item, WriteContext<Product> context)
    {
        context.Items["direct"] = context;
        return HookResult.Continue;
    }
}

public sealed class ContextViewRecorder(Recorder recorder) : IBeforeUpdate<IAuditable>
{
    public ValueTask<HookResult> BeforeUpdate(IAuditable item, WriteContext<IAuditable> context)
    {
        var direct = (WriteContext<Product>)context.Items["direct"]!;
        recorder.Events.Add($"entity:{context.EntityType.Name}");
        recorder.Events.Add($"operation:{context.Operation}");
        recorder.Events.Add($"user:{ReferenceEquals(context.User, direct.User)}");
        recorder.Events.Add($"db:{ReferenceEquals(context.DbContext, direct.DbContext)}");
        recorder.Events.Add($"items:{ReferenceEquals(context.Items, direct.Items)}");
        recorder.Events.Add($"cancellation:{context.CancellationToken == direct.CancellationToken}");
        recorder.Events.Add($"invocation:{ReferenceEquals(context.Invocation, direct.Invocation)}");
        recorder.Events.Add($"original:{ReferenceEquals(context.OriginalValues, direct.OriginalValues)}:{context.OriginalValues?["Name"]}");
        recorder.Events.Add($"changed:{ReferenceEquals(context.ChangedProperties, direct.ChangedProperties)}:{string.Join(",", context.ChangedProperties)}");
        return HookResult.Continue;
    }
}

public sealed class DirectAndBaseStamp(Recorder recorder) : IBeforeInsert<Product>, IBeforeInsert<ITenantOwned>
{
    public ValueTask<HookResult> BeforeInsert(Product item, WriteContext<Product> context)
    {
        recorder.Events.Add("direct:" + item.Name);
        return HookResult.Continue;
    }

    public ValueTask<HookResult> BeforeInsert(ITenantOwned item, WriteContext<ITenantOwned> context)
    {
        recorder.Events.Add("base:" + ((Product)item).Name);
        return HookResult.Continue;
    }
}
