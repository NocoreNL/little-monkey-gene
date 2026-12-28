using LittleMonkeyGene.MultiContext.Tests.Shared;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.MultiContext.Tests.Store;

public class Product : ITenantOwned
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    [Precision(18, 2)]
    public decimal Price { get; set; }

    public int SupplierId { get; set; }

    public Supplier Supplier { get; set; } = null!;

    public int TenantId { get; set; }
}

/// <summary>
/// The store: products and the suppliers they come from.
/// </summary>
/// <param name="options">The options.</param>
[ApiContext]
public class StoreContext(DbContextOptions<StoreContext> options) : DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();

    public DbSet<Supplier> Suppliers => Set<Supplier>();
}
