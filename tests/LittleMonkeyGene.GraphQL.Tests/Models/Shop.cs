using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.GraphQL.Tests.Models;

public enum ProductStatus
{
    Active,
    OutOfStock,
}

public class Category
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public List<Product> Products { get; set; } = [];
}

public class Product
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public decimal Price { get; set; }

    public ProductStatus Status { get; set; }

    public int? Stock { get; set; }

    public decimal Total { get; set; }

    public int Version { get; private set; }

    public int CategoryId { get; set; }

    public Category Category { get; set; } = null!;

    public List<StockLevel> StockLevels { get; set; } = [];
}

public class StockLevel
{
    public int ProductId { get; set; }

    public string Warehouse { get; set; } = string.Empty;

    public int Quantity { get; set; }

    public Product Product { get; set; } = null!;
}

/// <summary>
/// <see cref="Product.Total"/> is computed by the database; <see cref="StockLevel"/> has a composite key.
/// </summary>
public class ShopContext(DbContextOptions<ShopContext> options) : DbContext(options)
{
    public DbSet<Category> Categories => Set<Category>();

    public DbSet<Product> Products => Set<Product>();

    public DbSet<StockLevel> StockLevels => Set<StockLevel>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Product>().Property(p => p.Total).HasComputedColumnSql("Price * 2");
        modelBuilder.Entity<Product>().Property(p => p.Version);
        modelBuilder.Entity<StockLevel>().HasKey(s => new { s.ProductId, s.Warehouse });
    }
}
