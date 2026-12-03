using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.EndToEnd.Tests;

public interface ITenantOwned
{
    int TenantId { get; }
}

public interface ICurrentTenant
{
    int Id { get; }
}

public sealed class FixedTenant(int id) : ICurrentTenant
{
    public int Id { get; } = id;
}

public class Category
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public List<Product> Products { get; set; } = [];
}

public class Product : ITenantOwned
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public double Price { get; set; }

    public bool Discontinued { get; set; }

    public int TenantId { get; set; }

    public int CategoryId { get; set; }

    public Category Category { get; set; } = null!;
}

[ApiContext]
public partial class ShopContext(DbContextOptions<ShopContext> options) : DbContext(options)
{
    public DbSet<Category> Categories => Set<Category>();

    public DbSet<Product> Products => Set<Product>();
}
