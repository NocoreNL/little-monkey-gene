using System.Linq.Expressions;

namespace LittleMonkeyGene.EndToEnd.Tests;

public sealed class TenantFilter(CurrentTenant tenant) : IFilter<ITenantOwned>
{
    public Expression<Func<ITenantOwned, bool>> Filter(ReadContext context)
        => e => e.TenantId == tenant.Id;
}

public sealed class ActiveOnlyFilter : IFilter<Product>, IScoped<Product>
{
    public static void Scope(FilterScope<Product> scope) => scope.AtRoot();

    public Expression<Func<Product, bool>> Filter(ReadContext context) => p => !p.Discontinued;
}

public sealed class PriceValidator : IValidate<Product>
{
    public ValueTask<HookResult> Validate(Product item, WriteContext<Product> context)
        => item.Price < 0 ? HookResult.Reject(ProblemKind.Invalid, "Price must be positive") : HookResult.Continue;
}

public sealed class NameTrimmer : IBeforeInsert<Product>
{
    public ValueTask<HookResult> BeforeInsert(Product item, WriteContext<Product> context)
    {
        item.Name = item.Name.Trim();
        return HookResult.Continue;
    }
}

public sealed class UpdateNameTrimmer : IBeforeUpdate<Product>
{
    public ValueTask<HookResult> BeforeUpdate(Product item, WriteContext<Product> context)
    {
        item.Name = item.Name.Trim();
        return HookResult.Continue;
    }
}
