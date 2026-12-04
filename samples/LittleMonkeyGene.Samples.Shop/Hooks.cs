using System.Linq.Expressions;

namespace LittleMonkeyGene.Samples.Shop;

/// <summary>
/// The tenant of a request, taken from the <c>X-Tenant</c> header.
/// </summary>
/// <param name="Id">The tenant's number.</param>
public sealed record Tenant(int Id);

/// <summary>
/// The tenant of the current scope, set by <see cref="TenantContext"/>.
/// </summary>
public sealed class CurrentTenant
{
    /// <summary>
    /// Gets or sets the tenant's number.
    /// </summary>
    public int Id { get; set; }
}

/// <summary>
/// Makes the caller's tenant the scope's tenant. It only sets a value, so running it twice is harmless.
/// </summary>
/// <param name="current">The scope's tenant.</param>
public sealed class TenantContext(CurrentTenant current) : ICallerContext<Tenant>
{
    /// <inheritdoc/>
    public ValueTask Apply(Tenant value, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(value);
        current.Id = value.Id;
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Shows every tenant-owned entity to its own tenant only.
/// </summary>
/// <param name="tenant">The scope's tenant.</param>
public sealed class TenantFilter(CurrentTenant tenant) : IFilter<ITenantOwned>
{
    /// <inheritdoc/>
    public Expression<Func<ITenantOwned, bool>> Filter(ReadContext context) => e => e.TenantId == tenant.Id;
}

/// <summary>
/// Hides retired products from every read.
/// </summary>
public sealed class RetiredHiddenFilter : IFilter<Product>
{
    /// <inheritdoc/>
    public Expression<Func<Product, bool>> Filter(ReadContext context) => p => p.Status != ProductStatus.Retired;
}

/// <summary>
/// Lets signed-in users only work with products.
/// </summary>
public sealed class ProductAuthorizer : IAuthorize<Product>
{
    /// <inheritdoc/>
    public ValueTask<HookResult> Authorize(AuthorizeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.User.Identity?.IsAuthenticated == true
            ? HookResult.Continue
            : HookResult.Reject(ProblemKind.Forbidden, "Sign in to work with products.");
    }
}

/// <summary>
/// Refuses negative prices.
/// </summary>
public sealed class PriceValidator : IValidate<Product>
{
    /// <inheritdoc/>
    public ValueTask<HookResult> Validate(Product item, WriteContext<Product> context)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Price < 0 ? HookResult.Reject(ProblemKind.Invalid, "The price cannot be negative.") : HookResult.Continue;
    }
}
