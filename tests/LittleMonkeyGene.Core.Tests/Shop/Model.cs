using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.Core.Tests.Shop;

public interface ITenantOwned
{
    int TenantId { get; }
}

public interface IAuditable
{
    string Name { get; set; }
}

public interface ISoftDeletable
{
    bool Discontinued { get; set; }
}

public interface ICurrentTenant
{
    int Id { get; }
}

public class Category : IAuditable
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public List<Product> Products { get; set; } = [];
}

public class Product : ITenantOwned, IAuditable, ISoftDeletable
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public double Price { get; set; }

    public bool Discontinued { get; set; }

    public int TenantId { get; set; }

    public int CategoryId { get; set; }

    public Category Category { get; set; } = null!;
}

public class ShopContext(DbContextOptions<ShopContext> options) : DbContext(options)
{
    public DbSet<Category> Categories => Set<Category>();

    public DbSet<Product> Products => Set<Product>();
}
