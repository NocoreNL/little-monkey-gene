using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.OData.Tests.Models;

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

    public ProductStatus Status { get; set; }

    public int? Stock { get; set; }

    public bool Discontinued { get; set; }

    public float Rating { get; set; }

    public Guid Token { get; set; }

    public DateTimeOffset Created { get; set; }

    public int CategoryId { get; set; }

    public Category Category { get; set; } = null!;
}

public class ShopContext(DbContextOptions<ShopContext> options) : DbContext(options)
{
    public DbSet<Category> Categories => Set<Category>();

    public DbSet<Product> Products => Set<Product>();
}
