using LittleMonkeyGene.MultiContext.Tests.Shared;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.MultiContext.Tests.Purchasing;

public class PurchaseOrder : ITenantOwned
{
    public int Id { get; set; }

    public int SupplierId { get; set; }

    public Supplier Supplier { get; set; } = null!;

    public int Quantity { get; set; }

    public int TenantId { get; set; }
}

/// <summary>
/// Purchasing: the same suppliers as the store, and the orders placed with them.
/// </summary>
/// <param name="options">The options.</param>
[ApiContext]
public class PurchasingContext(DbContextOptions<PurchasingContext> options) : DbContext(options)
{
    public DbSet<Supplier> Suppliers => Set<Supplier>();

    public DbSet<PurchaseOrder> PurchaseOrders => Set<PurchaseOrder>();
}

/// <summary>
/// Records each update of a supplier through purchasing as <c>purchasing:{id}</c>. Limited to purchasing: the store's
/// updates of the same <see cref="Supplier"/> type do not run it.
/// </summary>
/// <param name="trail">The host's audit trail.</param>
public sealed class PurchasingSupplierAudit(AuditTrail trail) : IAfterUpdate<Supplier>, IForContext<PurchasingContext>
{
    public ValueTask<HookResult> AfterUpdate(Supplier item, WriteContext<Supplier> context)
    {
        ArgumentNullException.ThrowIfNull(item);
        trail.Entries.Enqueue($"purchasing:{item.Id}");
        return ValueTask.FromResult(HookResult.Continue);
    }
}
