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

    /// <summary>
    /// An owned reference: stored with the customer, not an entity of its own.
    /// </summary>
    public ContactInfo? Contact { get; set; }

    /// <summary>
    /// An owned collection.
    /// </summary>
    public List<CustomerTag> Tags { get; set; } = [];
}

/// <summary>
/// Owned by <see cref="Customer"/>. It owns <see cref="PagerInfo"/> in turn and references a regular <see cref="Address"/>.
/// </summary>
public class ContactInfo
{
    public string Phone { get; set; } = string.Empty;

    public PagerInfo? Pager { get; set; }

    /// <summary>
    /// A navigation from an owned type to a regular entity.
    /// </summary>
    public Address? Mailing { get; set; }
}

/// <summary>
/// Owned by <see cref="ContactInfo"/>: a nested owned reference.
/// </summary>
public class PagerInfo
{
    public string Number { get; set; } = string.Empty;
}

/// <summary>
/// The element of an owned collection of <see cref="Customer"/>.
/// </summary>
public class CustomerTag
{
    public string Label { get; set; } = string.Empty;

    /// <summary>
    /// A navigation from an owned collection element to a regular entity.
    /// </summary>
    public Address? Origin { get; set; }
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

    public string? Comment { get; set; }

    public int? ShipToId { get; set; }

    /// <summary>
    /// An optional reference to a tenant-filtered type.
    /// </summary>
    public Address? ShipTo { get; set; }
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

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Customer>(c =>
        {
            c.OwnsOne(x => x.Contact, contact => contact.OwnsOne(x => x.Pager));

            // Keyed by its label within the customer, so SQLite needs no generated key for the elements.
            c.OwnsMany(x => x.Tags, tag => tag.HasKey("CustomerId", nameof(CustomerTag.Label)));
        });
    }
}
