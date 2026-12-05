using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.Core.Tests.Shop;

public sealed class RecBefore(Recorder recorder) : IBeforeInsert<Product>
{
    public ValueTask<HookResult> BeforeInsert(Product item, WriteContext<Product> context)
    {
        recorder.Events.Add("before");
        return HookResult.Continue;
    }
}

public sealed class RecValidate(Recorder recorder) : IValidate<Product>
{
    public ValueTask<HookResult> Validate(Product item, WriteContext<Product> context)
    {
        recorder.Events.Add("validate");
        return HookResult.Continue;
    }
}

public sealed class RecAround(Recorder recorder) : IAroundInsert<Product>
{
    public ValueTask<HookResult> AroundInsert(Product item, WriteContext<Product> context, WriteStep next)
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

public sealed class RecAfter(Recorder recorder) : IAfterInsert<Product>
{
    public ValueTask<HookResult> AfterInsert(Product item, WriteContext<Product> context)
    {
        recorder.Events.Add("after");
        return HookResult.Continue;
    }
}

public sealed class RecCommitted(Recorder recorder) : IAfterInsertCommitted<Product>
{
    public ValueTask AfterInsertCommitted(Product item, WriteContext<Product> context)
    {
        recorder.Events.Add("committed");
        return ValueTask.CompletedTask;
    }
}

public sealed class RenameBefore : IBeforeInsert<Product>
{
    public ValueTask<HookResult> BeforeInsert(Product item, WriteContext<Product> context)
    {
        item.Name = "Nail!";
        return HookResult.Continue;
    }
}

public sealed class NegativePriceBefore : IBeforeInsert<Product>
{
    public ValueTask<HookResult> BeforeInsert(Product item, WriteContext<Product> context)
    {
        item.Price = -1;
        return HookResult.Continue;
    }
}

public sealed class PriceValidator : IValidate<Product>
{
    public ValueTask<HookResult> Validate(Product item, WriteContext<Product> context)
        => item.Price < 0 ? HookResult.Reject(ProblemKind.Invalid, "Price must be positive") : HookResult.Continue;
}

public sealed class RejectBefore : IBeforeInsert<Product>
{
    public ValueTask<HookResult> BeforeInsert(Product item, WriteContext<Product> context)
        => HookResult.Reject(ProblemKind.Invalid, "No");
}

public sealed class IdRecordingAfter(Recorder recorder) : IAfterInsert<Product>
{
    public ValueTask<HookResult> AfterInsert(Product item, WriteContext<Product> context)
    {
        recorder.Events.Add(item.Id > 0 ? "id-set" : "id-missing");
        return HookResult.Continue;
    }
}

public sealed class RejectAfter : IAfterInsert<Product>
{
    public ValueTask<HookResult> AfterInsert(Product item, WriteContext<Product> context)
        => HookResult.Reject(ProblemKind.Conflict, "Too late");
}

public sealed class ThrowAfter : IAfterInsert<Product>
{
    public ValueTask<HookResult> AfterInsert(Product item, WriteContext<Product> context)
        => throw new InvalidOperationException("after failed");
}

public sealed class CopyAfter : IAfterInsert<Product>
{
    public ValueTask<HookResult> AfterInsert(Product item, WriteContext<Product> context)
    {
        context.Set<Product>().Add(new Product { Name = "Nail-copy", TenantId = item.TenantId, CategoryId = item.CategoryId });
        return HookResult.Continue;
    }
}

public sealed class ACommittedThrows : IAfterInsertCommitted<Product>
{
    public ValueTask AfterInsertCommitted(Product item, WriteContext<Product> context)
        => throw new InvalidOperationException("side effect failed");
}

public sealed class BCommittedRecords(Recorder recorder) : IAfterInsertCommitted<Product>
{
    public ValueTask AfterInsertCommitted(Product item, WriteContext<Product> context)
    {
        recorder.Events.Add("second-committed");
        return ValueTask.CompletedTask;
    }
}

public sealed class SkipAround : IAroundInsert<Product>
{
    public ValueTask<HookResult> AroundInsert(Product item, WriteContext<Product> context, WriteStep next)
        => HookResult.Continue;
}

[HookOrder(-10)]
public sealed class ZFirst(Recorder recorder) : IBeforeInsert<Product>
{
    public ValueTask<HookResult> BeforeInsert(Product item, WriteContext<Product> context)
    {
        recorder.Events.Add("ZFirst");
        return HookResult.Continue;
    }
}

public sealed class AFirst(Recorder recorder) : IBeforeInsert<Product>
{
    public ValueTask<HookResult> BeforeInsert(Product item, WriteContext<Product> context)
    {
        recorder.Events.Add("AFirst");
        return HookResult.Continue;
    }
}

public sealed class B(Recorder recorder) : IBeforeInsert<Product>
{
    public ValueTask<HookResult> BeforeInsert(Product item, WriteContext<Product> context)
    {
        recorder.Events.Add("B");
        return HookResult.Continue;
    }
}

public sealed class A(Recorder recorder) : IBeforeInsert<Product>
{
    public ValueTask<HookResult> BeforeInsert(Product item, WriteContext<Product> context)
    {
        recorder.Events.Add("A");
        return HookResult.Continue;
    }
}

[HookOrder(-1)]
public sealed class Outer(Recorder recorder) : IAroundInsert<Product>
{
    public ValueTask<HookResult> AroundInsert(Product item, WriteContext<Product> context, WriteStep next)
    {
        return Run();

        async ValueTask<HookResult> Run()
        {
            recorder.Events.Add("Outer-in");
            var result = await next();
            recorder.Events.Add("Outer-out");
            return result;
        }
    }
}

public sealed class Inner(Recorder recorder) : IAroundInsert<Product>
{
    public ValueTask<HookResult> AroundInsert(Product item, WriteContext<Product> context, WriteStep next)
    {
        return Run();

        async ValueTask<HookResult> Run()
        {
            recorder.Events.Add("Inner-in");
            var result = await next();
            recorder.Events.Add("Inner-out");
            return result;
        }
    }
}

public sealed class DenyInsert : IAuthorize<Product>
{
    public ValueTask<HookResult> Authorize(AuthorizeContext context)
        => context.Operation == Operation.Insert
            ? HookResult.Reject(ProblemKind.Forbidden, "No inserts")
            : HookResult.Continue;
}

public sealed class MissingService;

public sealed class ACommittedUnresolvable(MissingService missing) : IAfterInsertCommitted<Product>
{
    public ValueTask AfterInsertCommitted(Product item, WriteContext<Product> context)
    {
        _ = missing;
        return ValueTask.CompletedTask;
    }
}

public sealed class IdRecordingBefore(Recorder recorder) : IBeforeInsert<Product>
{
    public ValueTask<HookResult> BeforeInsert(Product item, WriteContext<Product> context)
    {
        recorder.Events.Add($"before-id:{item.Id}");
        return HookResult.Continue;
    }
}

public sealed class FailOnceAfter(Recorder recorder) : IAfterInsert<Product>
{
    public ValueTask<HookResult> AfterInsert(Product item, WriteContext<Product> context)
    {
        if (!recorder.Events.Contains("failed"))
        {
            recorder.Events.Add("failed");
            throw new TransientTestException();
        }

        return HookResult.Continue;
    }
}

public sealed class ItemSettingAuthorizer : IAuthorize<Product>
{
    public ValueTask<HookResult> Authorize(AuthorizeContext context)
    {
        context.Items["greeting"] = "hello";
        return HookResult.Continue;
    }
}

public sealed class ItemReadingBefore(Recorder recorder) : IBeforeInsert<Product>
{
    public ValueTask<HookResult> BeforeInsert(Product item, WriteContext<Product> context)
    {
        recorder.Events.Add(context.Items.TryGetValue("greeting", out var value) ? $"item:{value}" : "item-missing");
        return HookResult.Continue;
    }
}

public sealed class ThrowConcurrencyAround : IAroundInsert<Product>
{
    public ValueTask<HookResult> AroundInsert(Product item, WriteContext<Product> context, WriteStep next)
    {
        return Run();

        async ValueTask<HookResult> Run()
        {
            await next();
            throw new DbUpdateConcurrencyException("x");
        }
    }
}

public sealed class FailOnceWithTransientDbUpdateAround(Recorder recorder) : IAroundInsert<Product>
{
    public ValueTask<HookResult> AroundInsert(Product item, WriteContext<Product> context, WriteStep next)
    {
        return Run();

        async ValueTask<HookResult> Run()
        {
            var result = await next();
            if (!recorder.Events.Contains("failed"))
            {
                recorder.Events.Add("failed");
                throw new DbUpdateException("save failed", new TransientTestException());
            }

            return result;
        }
    }
}
