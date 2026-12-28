using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.Samples.Tiered.Data;

/// <summary>
/// A warehouse that holds items.
/// </summary>
public class Warehouse
{
    /// <summary>
    /// Gets or sets the key.
    /// </summary>
    public int Id { get; set; }

    /// <summary>
    /// Gets or sets the name.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the items the warehouse holds.
    /// </summary>
    public List<Item> Items { get; set; } = [];
}

/// <summary>
/// An item in stock at one warehouse.
/// </summary>
public class Item
{
    /// <summary>
    /// Gets or sets the key.
    /// </summary>
    public int Id { get; set; }

    /// <summary>
    /// Gets or sets the name.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the number in stock.
    /// </summary>
    public int Quantity { get; set; }

    /// <summary>
    /// Gets or sets the key of the warehouse that holds the item.
    /// </summary>
    public int WarehouseId { get; set; }

    /// <summary>
    /// Gets or sets the warehouse that holds the item.
    /// </summary>
    public Warehouse Warehouse { get; set; } = null!;
}

/// <summary>
/// An entry of the audit trail, which the API hides.
/// </summary>
public class AuditRecord
{
    /// <summary>
    /// Gets or sets the key.
    /// </summary>
    public int Id { get; set; }

    /// <summary>
    /// Gets or sets what happened.
    /// </summary>
    public string Text { get; set; } = string.Empty;
}

/// <summary>
/// The inventory database. It knows nothing of the API that serves it: the API project declares it.
/// </summary>
/// <param name="options">The context options.</param>
public class InventoryContext(DbContextOptions<InventoryContext> options) : DbContext(options)
{
    /// <summary>
    /// Gets the warehouses.
    /// </summary>
    public DbSet<Warehouse> Warehouses => Set<Warehouse>();

    /// <summary>
    /// Gets the items.
    /// </summary>
    public DbSet<Item> Items => Set<Item>();

    /// <summary>
    /// Gets the audit trail.
    /// </summary>
    public DbSet<AuditRecord> AuditRecords => Set<AuditRecord>();
}
