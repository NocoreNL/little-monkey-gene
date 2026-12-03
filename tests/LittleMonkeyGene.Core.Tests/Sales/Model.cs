using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.Core.Tests.Sales;

public enum OrderStatus
{
    Open,
    Closed,
}

public interface INamed
{
    string Name { get; }
}

public interface ITenantOwned
{
    int TenantId { get; }
}

public class Customer : ITenantOwned, INamed
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public int Age { get; set; }

    public int TenantId { get; set; }

    public Address? Address { get; set; }

    public List<Order> Orders { get; set; } = [];

    /// <summary>
    /// A navigation in the EF model that is deliberately not registered in the API model.
    /// </summary>
    public CustomerNote? Note { get; set; }
}

public class Address : ITenantOwned
{
    public int Id { get; set; }

    public string City { get; set; } = string.Empty;

    public int TenantId { get; set; }
}

public class Order
{
    public int Id { get; set; }

    public int? CustomerId { get; set; }

    public Customer? Customer { get; set; }

    public OrderStatus Status { get; set; }

    public List<OrderLine> Lines { get; set; } = [];
}

public class OrderLine : ITenantOwned
{
    public int Id { get; set; }

    public int OrderId { get; set; }

    public Order Order { get; set; } = null!;

    public string ProductName { get; set; } = string.Empty;

    public int Quantity { get; set; }

    public int TenantId { get; set; }
}

/// <summary>
/// An entity of the EF model (reached through <see cref="Customer.Note"/>, no set) that the API model never registers.
/// </summary>
public class CustomerNote
{
    public int Id { get; set; }

    public string Text { get; set; } = string.Empty;
}

public class SalesContext(DbContextOptions<SalesContext> options) : DbContext(options)
{
    public DbSet<Customer> Customers => Set<Customer>();

    public DbSet<Address> Addresses => Set<Address>();

    public DbSet<Order> Orders => Set<Order>();

    public DbSet<OrderLine> OrderLines => Set<OrderLine>();
}
