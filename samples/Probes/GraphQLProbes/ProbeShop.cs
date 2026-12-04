// Copy of samples/LittleMonkeyGene.Samples.Shop/Shop.cs for the projection probe only, with the two navigations the
// sample does not have yet (Product.StockLevels, StockLevel.Product). No [ApiContext]: no generator runs here.
using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace GraphQLProbes.Shop;

public enum ProductStatus
{
    Active,
    Retired,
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

    public double Price { get; set; }

    public bool Discontinued { get; set; }

    public ProductStatus Status { get; set; }

    public int TenantId { get; set; }

    public int CategoryId { get; set; }

    public Category Category { get; set; } = null!;

    // Probe only.
    public List<StockLevel> StockLevels { get; set; } = [];
}

public class Supplier
{
    public string Code { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;
}

public class StockLevel
{
    public int ProductId { get; set; }

    public string Warehouse { get; set; } = string.Empty;

    public int Quantity { get; set; }

    // Probe only.
    public Product Product { get; set; } = null!;
}

public class ProbeShopContext : DbContext
{
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Probe; published builds use the compiled model.")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Probe; published builds use the compiled model.")]
    public ProbeShopContext(DbContextOptions<ProbeShopContext> options)
        : base(options)
    {
    }

    public DbSet<Category> Categories => Set<Category>();

    public DbSet<Product> Products => Set<Product>();

    public DbSet<Supplier> Suppliers => Set<Supplier>();

    public DbSet<StockLevel> StockLevels => Set<StockLevel>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Supplier>().HasKey(s => s.Code);
        modelBuilder.Entity<StockLevel>().HasKey(nameof(StockLevel.ProductId), nameof(StockLevel.Warehouse));
    }
}

// For dotnet ef dbcontext optimize only.
public class ProbeShopContextFactory : IDesignTimeDbContextFactory<ProbeShopContext>
{
    public ProbeShopContext CreateDbContext(string[] args)
        => new(new DbContextOptionsBuilder<ProbeShopContext>().UseSqlite("Data Source=:memory:").Options);
}
