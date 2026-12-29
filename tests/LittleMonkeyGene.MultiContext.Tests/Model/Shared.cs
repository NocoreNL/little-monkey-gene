using System.Collections.Concurrent;
using System.Linq.Expressions;
using LittleMonkeyGene.MultiContext.Tests.Purchasing;
using LittleMonkeyGene.MultiContext.Tests.Store;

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

/// <summary>
/// The buyer of a purchasing request, taken from the <c>X-Buyer</c> header.
/// </summary>
/// <param name="Name">The buyer's name.</param>
public sealed record Buyer(string Name);

/// <summary>
/// The buyer of the current scope, set by <see cref="BuyerContext"/>.
/// </summary>
public sealed class CurrentBuyer
{
    public string? Name { get; set; }
}

/// <summary>
/// Makes the caller's buyer the scope's buyer. Required, and limited to purchasing: a purchasing call without a buyer
/// fails closed, and the store neither asks for a buyer nor takes one.
/// </summary>
/// <param name="current">The scope's buyer.</param>
public sealed class BuyerContext(CurrentBuyer current) : ICallerContext<Buyer>, IForContext<PurchasingContext>
{
    public ValueTask Apply(Buyer value, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(value);
        current.Name = value.Name;
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// What the audit hooks recorded; a singleton of the host.
/// </summary>
public sealed class AuditTrail
{
    /// <summary>
    /// Gets the entries, in the order they were recorded.
    /// </summary>
    public ConcurrentQueue<string> Entries { get; } = new();
}

/// <summary>
/// Refuses a supplier without a code. It has no marker, so it runs for the writes of both contexts.
/// </summary>
public sealed class SupplierCodeCheck : IValidate<Supplier>
{
    public ValueTask<HookResult> Validate(Supplier item, WriteContext<Supplier> context)
    {
        ArgumentNullException.ThrowIfNull(item);
        return ValueTask.FromResult(string.IsNullOrWhiteSpace(item.Code)
            ? HookResult.Reject(ProblemKind.Invalid, "A supplier needs a code.")
            : HookResult.Continue);
    }
}

/// <summary>
/// The average length of the suppliers' names. It names no entity type and has no marker, so both contexts serve it;
/// its authorizer, <see cref="SupplierAverageAuthorizer"/>, is limited to the store.
/// </summary>
public sealed class SupplierAverage : IFunction<NoArgs, int>
{
    public int Invoke(NoArgs args, FunctionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var lengths = context.Query.Set<Supplier>().Select(s => s.Name.Length).ToList();
        return lengths.Count == 0 ? 0 : (int)Math.Round(lengths.Average());
    }
}

/// <summary>
/// Allows <see cref="SupplierAverage"/> to every caller, in the store only: purchasing serves the operation without
/// an authorizer.
/// </summary>
public sealed class SupplierAverageAuthorizer : IAuthorize<SupplierAverage>, IForContext<StoreContext>
{
    public ValueTask<HookResult> Authorize(AuthorizeContext context) => ValueTask.FromResult(HookResult.Continue);
}
