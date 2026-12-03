using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.EndToEnd.Tests;

public interface ITenantOwned
{
    int TenantId { get; }
}

public sealed record Tenant(int Id);

public sealed class CurrentTenant
{
    public int Id { get; set; }
}

public sealed class TenantContext(CurrentTenant current) : ICallerContext<Tenant>
{
    public ValueTask Apply(Tenant value, CancellationToken cancellationToken)
    {
        current.Id = value.Id;
        return default;
    }
}

public sealed record Region(string Code);

[OptionalCallerContext]
public sealed class RegionContext : ICallerContext<Region>
{
    private static int applied;

    public static int Applied => Volatile.Read(ref applied);

    public ValueTask Apply(Region value, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref applied);
        return default;
    }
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
