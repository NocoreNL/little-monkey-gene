using System.Linq.Expressions;

namespace LittleMonkeyGene.Core.Tests.Shop;

public sealed class FixedTenant(int id) : ICurrentTenant
{
    public int Id { get; } = id;
}

public sealed class Recorder
{
    public List<string> Events { get; } = [];

    public List<IReadOnlyList<NavigationHop>> Paths { get; } = [];

    public List<Operation> Operations { get; } = [];
}

public sealed class TenantFilter(ICurrentTenant tenant) : IFilter<ITenantOwned>
{
    public Expression<Func<ITenantOwned, bool>> Filter(ReadContext context)
        => e => e.TenantId == tenant.Id;
}

public sealed class TenantViaCategoryFilter(ICurrentTenant tenant) : IFilter<ITenantOwned>, IScoped<ITenantOwned>
{
    public static void Scope(FilterScope<ITenantOwned> scope) => scope.Via<Category>(c => c.Products);

    public Expression<Func<ITenantOwned, bool>> Filter(ReadContext context) => e => e.TenantId == tenant.Id;
}

public sealed class TenantAtRootAsyncFilter(ICurrentTenant tenant) : IAsyncFilter<ITenantOwned>, IScoped<ITenantOwned>
{
    public static void Scope(FilterScope<ITenantOwned> scope) => scope.AtRoot();

    public ValueTask<Expression<Func<ITenantOwned, bool>>> FilterAsync(ReadContext context)
        => new(e => e.TenantId == tenant.Id);
}

public sealed class ActiveOnlyFilter : IFilter<Product>, IScoped<Product>
{
    public static void Scope(FilterScope<Product> scope) => scope.AtRoot();

    public Expression<Func<Product, bool>> Filter(ReadContext context) => p => !p.Discontinued;
}

public sealed class ActiveExceptViaCategory : IFilter<Product>, IScoped<Product>
{
    public static void Scope(FilterScope<Product> scope) => scope.Except<Category>(c => c.Products);

    public Expression<Func<Product, bool>> Filter(ReadContext context) => p => !p.Discontinued;
}

public sealed class CheapAsyncFilter : IAsyncFilter<Product>
{
    public async ValueTask<Expression<Func<Product, bool>>> FilterAsync(ReadContext context)
    {
        await Task.Yield();
        return p => p.Price < 25;
    }
}

public sealed class ExplicitScopeFilter : IFilter<Product>, IScoped<Product>
{
    static void IScoped<Product>.Scope(FilterScope<Product> scope) => scope.AtRoot();

    public Expression<Func<Product, bool>> Filter(ReadContext context) => p => p.Name == "Saw";
}

public sealed class PathRecordingFilter(Recorder recorder) : IFilter<Product>
{
    public Expression<Func<Product, bool>> Filter(ReadContext context)
    {
        recorder.Paths.Add(context.Path);
        return p => true;
    }
}

public sealed class DenyProducts : IAuthorize<Product>
{
    public ValueTask<HookResult> Authorize(AuthorizeContext context)
        => context.Operation == Operation.Read
            ? HookResult.Reject(ProblemKind.Forbidden, "No products for you")
            : HookResult.Continue;
}
