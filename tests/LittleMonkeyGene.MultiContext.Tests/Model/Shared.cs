using System.Linq.Expressions;

namespace LittleMonkeyGene.MultiContext.Tests.Shared;

/// <summary>
/// An entity that belongs to one tenant.
/// </summary>
public interface ITenantOwned
{
    /// <summary>
    /// Gets or sets the tenant the entity belongs to.
    /// </summary>
    int TenantId { get; set; }
}

/// <summary>
/// A supplier: one CLR type, exposed by both contexts.
/// </summary>
public class Supplier : ITenantOwned
{
    public int Id { get; set; }

    public string Code { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public int TenantId { get; set; }
}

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
    public int Id { get; set; }
}

/// <summary>
/// Makes the caller's tenant the scope's tenant. Required: a call without a tenant fails closed.
/// </summary>
/// <param name="current">The scope's tenant.</param>
public sealed class TenantContext(CurrentTenant current) : ICallerContext<Tenant>
{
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
    public Expression<Func<ITenantOwned, bool>> Filter(ReadContext context) => e => e.TenantId == tenant.Id;
}

/// <summary>
/// Counts the suppliers. It names no entity type and has no marker, so both contexts serve it, and it has no authorizer,
/// so each context logs that at startup.
/// </summary>
public sealed class SupplierCount : IFunction<NoArgs, int>
{
    public int Invoke(NoArgs args, FunctionContext context) => context.Query.Set<Supplier>().Count();
}
