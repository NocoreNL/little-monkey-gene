using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.OData.Tests.Models.Sales;

/// <summary>
/// A customer, with orders deep enough to expand three levels, sibling collections, two collections of types the
/// projection cannot build: <see cref="Gizmo"/> has no parameterless constructor, <see cref="Ticket"/> a property
/// without a setter, and three collections it cannot project: <see cref="Badges"/> has no setter,
/// <see cref="Coupons"/> cannot hold a list, and <see cref="Stamp"/> has a key without a setter.
/// </summary>
public class Customer
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public List<Order> Orders { get; set; } = [];

    public List<Address> Addresses { get; set; } = [];

    public List<Gizmo> Gizmos { get; set; } = [];

    public List<Ticket> Tickets { get; set; } = [];

    public ICollection<Badge> Badges { get; } = new HashSet<Badge>();

    public HashSet<Coupon> Coupons { get; set; } = [];

    public List<Stamp> Stamps { get; set; } = [];
}

/// <summary>
/// An address of a customer; the one in Berlin is hidden by <see cref="BerlinAddressFilter"/>.
/// </summary>
public class Address
{
    public int Id { get; set; }

    public int CustomerId { get; set; }

    public string City { get; set; } = string.Empty;

    public Customer Customer { get; set; } = null!;
}

/// <summary>
/// An order, whose concurrency token <c>Version</c> is a property OData exposes, with an internal note that tests of
/// hidden properties hide.
/// </summary>
public class Order
{
    public int Id { get; set; }

    public int CustomerId { get; set; }

    public string Number { get; set; } = string.Empty;

    public DateTimeOffset Placed { get; set; }

    public Guid Version { get; set; }

    public string? InternalNote { get; set; }

    public Customer Customer { get; set; } = null!;

    public List<OrderLine> Lines { get; set; } = [];
}

/// <summary>
/// A line of an order, hidden at the root by <see cref="LinesOnlyThroughOrdersFilter"/>, with an optional item.
/// </summary>
public class OrderLine
{
    public int Id { get; set; }

    public int OrderId { get; set; }

    public int Quantity { get; set; }

    public int? ItemId { get; set; }

    public Order Order { get; set; } = null!;

    public Item? Item { get; set; }

    public List<Allocation> Allocations { get; set; } = [];
}

/// <summary>
/// An item a line refers to; a hidden one is hidden by <see cref="HiddenItemFilter"/>.
/// </summary>
public class Item
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public bool Hidden { get; set; }
}

/// <summary>
/// An allocation of a line to a warehouse; an empty one is hidden by <see cref="EmptyAllocationFilter"/>.
/// </summary>
public class Allocation
{
    public int Id { get; set; }

    public int OrderLineId { get; set; }

    public string Warehouse { get; set; } = string.Empty;

    public int Quantity { get; set; }

    public OrderLine Line { get; set; } = null!;
}

/// <summary>
/// A gizmo, which has no parameterless constructor: EF Core binds its constructor, a projection cannot.
/// </summary>
/// <param name="name">The name.</param>
public class Gizmo(string name)
{
    public int Id { get; set; }

    public int CustomerId { get; set; }

    public string Name { get; set; } = name;
}

/// <summary>
/// A ticket, whose <c>Revision</c> has no setter: EF Core maps it through its backing field, a projection cannot set it.
/// </summary>
public class Ticket
{
    // EF Core writes the field; nothing else does.
#pragma warning disable CS0649
    private int _revision;
#pragma warning restore CS0649

    public int Id { get; set; }

    public int CustomerId { get; set; }

    public string Subject { get; set; } = string.Empty;

    public int Revision => _revision;
}

/// <summary>
/// A badge of a customer, reached through a collection without a setter.
/// </summary>
public class Badge
{
    public int Id { get; set; }

    public int CustomerId { get; set; }

    public string Label { get; set; } = string.Empty;
}

/// <summary>
/// A coupon of a customer, reached through a <see cref="HashSet{T}"/>, which cannot hold the list a projection builds,
/// and whose own reference to its customer has no setter.
/// </summary>
public class Coupon
{
    public int Id { get; set; }

    public int CustomerId { get; set; }

    public string Code { get; set; } = string.Empty;

    public Customer Customer { get; } = null!;
}

/// <summary>
/// A stamp, whose key has no setter: EF Core binds it through the constructor, a projection cannot set it.
/// </summary>
public class Stamp
{
    public Stamp()
    {
    }

    public Stamp(int id) => Id = id;

    public int Id { get; }

    public int CustomerId { get; set; }

    public string Label { get; set; } = string.Empty;
}

public class SalesContext(DbContextOptions<SalesContext> options) : DbContext(options)
{
    public DbSet<Customer> Customers => Set<Customer>();

    public DbSet<Address> Addresses => Set<Address>();

    public DbSet<Order> Orders => Set<Order>();

    public DbSet<OrderLine> OrderLines => Set<OrderLine>();

    public DbSet<Item> Items => Set<Item>();

    public DbSet<Allocation> Allocations => Set<Allocation>();

    public DbSet<Gizmo> Gizmos => Set<Gizmo>();

    public DbSet<Ticket> Tickets => Set<Ticket>();

    public DbSet<Badge> Badges => Set<Badge>();

    public DbSet<Coupon> Coupons => Set<Coupon>();

    public DbSet<Stamp> Stamps => Set<Stamp>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Customer>(customer =>
        {
            // The one alternate key of the OData tests: no test changes a customer's values (a PUT sends them back
            // unchanged), and an alternate key is not in $metadata.
            customer.HasAlternateKey(c => c.Name);
            customer.HasMany(c => c.Orders).WithOne(o => o.Customer).HasForeignKey(o => o.CustomerId);
            customer.HasMany(c => c.Addresses).WithOne(a => a.Customer).HasForeignKey(a => a.CustomerId);
            customer.HasMany(c => c.Gizmos).WithOne().HasForeignKey(g => g.CustomerId);
            customer.HasMany(c => c.Tickets).WithOne().HasForeignKey(t => t.CustomerId);
            customer.HasMany(c => c.Badges).WithOne().HasForeignKey(b => b.CustomerId);
            customer.HasMany(c => c.Coupons).WithOne(c => c.Customer).HasForeignKey(c => c.CustomerId);
            customer.HasMany(c => c.Stamps).WithOne().HasForeignKey(s => s.CustomerId);
        });
        modelBuilder.Entity<Order>(order =>
        {
            order.Property(o => o.Version).IsConcurrencyToken();
            order.HasMany(o => o.Lines).WithOne(l => l.Order).HasForeignKey(l => l.OrderId);
        });
        modelBuilder.Entity<OrderLine>(line =>
        {
            line.HasOne(l => l.Item).WithMany().HasForeignKey(l => l.ItemId);
            line.HasMany(l => l.Allocations).WithOne(a => a.Line).HasForeignKey(a => a.OrderLineId);
        });
        modelBuilder.Entity<Ticket>().Property(t => t.Revision).HasField("_revision");
        modelBuilder.Entity<Stamp>().Property(s => s.Id).ValueGeneratedNever();
    }
}

/// <summary>
/// Hides the items marked hidden.
/// </summary>
public sealed class HiddenItemFilter : IFilter<Item>
{
    public Expression<Func<Item, bool>> Filter(ReadContext context) => i => !i.Hidden;
}

/// <summary>
/// Hides the addresses in Berlin.
/// </summary>
public sealed class BerlinAddressFilter : IFilter<Address>
{
    public Expression<Func<Address, bool>> Filter(ReadContext context) => a => a.City != "Berlin";
}

/// <summary>
/// Hides the allocations of nothing.
/// </summary>
public sealed class EmptyAllocationFilter : IFilter<Allocation>
{
    public Expression<Func<Allocation, bool>> Filter(ReadContext context) => a => a.Quantity > 0;
}

/// <summary>
/// Hides every order line at the root, so that lines are seen only through their order.
/// </summary>
public sealed class LinesOnlyThroughOrdersFilter : IFilter<OrderLine>, IScoped<OrderLine>
{
    public static void Scope(FilterScope<OrderLine> scope) => scope.AtRoot();

    public Expression<Func<OrderLine, bool>> Filter(ReadContext context) => l => false;
}

/// <summary>
/// The entity sets <see cref="EntitySets"/> builds for OData from the entity table of <see cref="SalesContext"/>,
/// with every property and navigation exposed.
/// </summary>
internal static class SalesOData
{
    public static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        new EntitySetEntry<Customer>(
            "Customers",
            () => new Customer(),
            null,
            [
                new PropertyEntry<Customer, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Customer, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
            ],
            [
                new CollectionEntry<Customer, Order>("Orders", e => e.Orders, e => e.Orders),
                new CollectionEntry<Customer, Address>("Addresses", e => e.Addresses, e => e.Addresses),
                new CollectionEntry<Customer, Gizmo>("Gizmos", e => e.Gizmos, e => e.Gizmos),
                new CollectionEntry<Customer, Ticket>("Tickets", e => e.Tickets, e => e.Tickets),
                new CollectionEntry<Customer, Badge>("Badges", e => e.Badges, e => e.Badges),
                new CollectionEntry<Customer, Coupon>("Coupons", e => e.Coupons, e => e.Coupons),
                new CollectionEntry<Customer, Stamp>("Stamps", e => e.Stamps, e => e.Stamps),
            ]),
        new EntitySetEntry<Address>(
            "Addresses",
            () => new Address(),
            null,
            [
                new PropertyEntry<Address, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Address, int>("CustomerId", e => e.CustomerId, e => e.CustomerId, (e, v) => e.CustomerId = v),
                new PropertyEntry<Address, string>("City", e => e.City, e => e.City, (e, v) => e.City = v),
            ],
            [
                new ReferenceEntry<Address, Customer>("Customer", e => e.Customer, e => e.Customer),
            ]),
        new EntitySetEntry<Order>(
            "Orders",
            () => new Order(),
            null,
            [
                new PropertyEntry<Order, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Order, int>("CustomerId", e => e.CustomerId, e => e.CustomerId, (e, v) => e.CustomerId = v),
                new PropertyEntry<Order, string>("Number", e => e.Number, e => e.Number, (e, v) => e.Number = v),
                new PropertyEntry<Order, DateTimeOffset>("Placed", e => e.Placed, e => e.Placed, (e, v) => e.Placed = v),
                new PropertyEntry<Order, Guid>("Version", e => e.Version, e => e.Version, (e, v) => e.Version = v),
                new PropertyEntry<Order, string?>("InternalNote", e => e.InternalNote, e => e.InternalNote, (e, v) => e.InternalNote = v),
            ],
            [
                new ReferenceEntry<Order, Customer>("Customer", e => e.Customer, e => e.Customer),
                new CollectionEntry<Order, OrderLine>("Lines", e => e.Lines, e => e.Lines),
            ]),
        new EntitySetEntry<OrderLine>(
            "OrderLines",
            () => new OrderLine(),
            null,
            [
                new PropertyEntry<OrderLine, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<OrderLine, int>("OrderId", e => e.OrderId, e => e.OrderId, (e, v) => e.OrderId = v),
                new PropertyEntry<OrderLine, int>("Quantity", e => e.Quantity, e => e.Quantity, (e, v) => e.Quantity = v),
                new PropertyEntry<OrderLine, int?>("ItemId", e => e.ItemId, e => e.ItemId, (e, v) => e.ItemId = v),
            ],
            [
                new ReferenceEntry<OrderLine, Order>("Order", e => e.Order, e => e.Order),
                new ReferenceEntry<OrderLine, Item>("Item", e => e.Item, e => e.Item),
                new CollectionEntry<OrderLine, Allocation>("Allocations", e => e.Allocations, e => e.Allocations),
            ]),
        new EntitySetEntry<Item>(
            "Items",
            () => new Item(),
            null,
            [
                new PropertyEntry<Item, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Item, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
                new PropertyEntry<Item, bool>("Hidden", e => e.Hidden, e => e.Hidden, (e, v) => e.Hidden = v),
            ],
            []),
        new EntitySetEntry<Allocation>(
            "Allocations",
            () => new Allocation(),
            null,
            [
                new PropertyEntry<Allocation, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Allocation, int>("OrderLineId", e => e.OrderLineId, e => e.OrderLineId, (e, v) => e.OrderLineId = v),
                new PropertyEntry<Allocation, string>("Warehouse", e => e.Warehouse, e => e.Warehouse, (e, v) => e.Warehouse = v),
                new PropertyEntry<Allocation, int>("Quantity", e => e.Quantity, e => e.Quantity, (e, v) => e.Quantity = v),
            ],
            [
                new ReferenceEntry<Allocation, OrderLine>("Line", e => e.Line, e => e.Line),
            ]),
        new EntitySetEntry<Gizmo>(
            "Gizmos",
            null,
            null,
            [
                new PropertyEntry<Gizmo, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Gizmo, int>("CustomerId", e => e.CustomerId, e => e.CustomerId, (e, v) => e.CustomerId = v),
                new PropertyEntry<Gizmo, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
            ],
            []),
        new EntitySetEntry<Ticket>(
            "Tickets",
            () => new Ticket(),
            null,
            [
                new PropertyEntry<Ticket, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Ticket, int>("CustomerId", e => e.CustomerId, e => e.CustomerId, (e, v) => e.CustomerId = v),
                new PropertyEntry<Ticket, string>("Subject", e => e.Subject, e => e.Subject, (e, v) => e.Subject = v),
                new PropertyEntry<Ticket, int>("Revision", e => e.Revision, e => e.Revision, null),
            ],
            []),
        new EntitySetEntry<Badge>(
            "Badges",
            () => new Badge(),
            null,
            [
                new PropertyEntry<Badge, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Badge, int>("CustomerId", e => e.CustomerId, e => e.CustomerId, (e, v) => e.CustomerId = v),
                new PropertyEntry<Badge, string>("Label", e => e.Label, e => e.Label, (e, v) => e.Label = v),
            ],
            []),
        new EntitySetEntry<Coupon>(
            "Coupons",
            () => new Coupon(),
            null,
            [
                new PropertyEntry<Coupon, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Coupon, int>("CustomerId", e => e.CustomerId, e => e.CustomerId, (e, v) => e.CustomerId = v),
                new PropertyEntry<Coupon, string>("Code", e => e.Code, e => e.Code, (e, v) => e.Code = v),
            ],
            [
                new ReferenceEntry<Coupon, Customer>("Customer", e => e.Customer, e => e.Customer),
            ]),
        new EntitySetEntry<Stamp>(
            "Stamps",
            () => new Stamp(),
            null,
            [
                new PropertyEntry<Stamp, int>("Id", e => e.Id, e => e.Id, null),
                new PropertyEntry<Stamp, int>("CustomerId", e => e.CustomerId, e => e.CustomerId, (e, v) => e.CustomerId = v),
                new PropertyEntry<Stamp, string>("Label", e => e.Label, e => e.Label, (e, v) => e.Label = v),
            ],
            []),
    ];

    public static IReadOnlyList<EntitySet> Sets { get; } = EntitySets.Build(Entries, ODataProtocol.Instance);
}

/// <summary>
/// Seeds the sales database, every key explicit.
/// </summary>
internal static class SalesSeed
{
    public static void Add(SalesContext context)
    {
        var ada = new Customer { Id = 1, Name = "Ada" };
        var bob = new Customer { Id = 2, Name = "Bob" };
        context.Customers.AddRange(ada, bob);
        for (var n = 1; n <= 25; n++)
        {
            context.Orders.Add(new Order
            {
                Id = n,
                CustomerId = 1,
                Number = $"A-{n:00}",
                InternalNote = $"Q7X9-{n:00}",
                Version = new Guid($"00000000-0000-0000-0000-0000000000{n:00}"),
                Placed = new DateTimeOffset(2026, 1, n, 12, 0, 0, TimeSpan.Zero),
            });
        }

        context.Orders.Add(new Order
        {
            Id = 26,
            CustomerId = 2,
            Number = "B-01",
            InternalNote = "Q7X9-26",
            Version = new Guid("00000000-0000-0000-0000-000000000026"),
            Placed = new DateTimeOffset(2026, 2, 1, 12, 0, 0, TimeSpan.Zero),
        });
        context.Items.AddRange(
            new Item { Id = 1, Name = "Bolt" },
            new Item { Id = 2, Name = "Secret", Hidden = true });
        context.OrderLines.AddRange(
            new OrderLine { Id = 1, OrderId = 1, Quantity = 3, ItemId = 1 },
            new OrderLine { Id = 2, OrderId = 1, Quantity = 5, ItemId = 2 },
            new OrderLine { Id = 3, OrderId = 1, Quantity = 7 });
        for (var n = 1; n <= 22; n++)
        {
            context.Allocations.Add(new Allocation { Id = n, OrderLineId = 1, Warehouse = $"W{n:00}", Quantity = n });
        }

        context.Allocations.Add(new Allocation { Id = 23, OrderLineId = 1, Warehouse = "W23", Quantity = 0 });
        context.Addresses.AddRange(
            new Address { Id = 1, CustomerId = 1, City = "Amsterdam" },
            new Address { Id = 2, CustomerId = 1, City = "Berlin" },
            new Address { Id = 3, CustomerId = 1, City = "Utrecht" });
        context.Gizmos.Add(new Gizmo("g") { Id = 1, CustomerId = 1 });
        var ticket = new Ticket { Id = 1, CustomerId = 1, Subject = "help" };
        context.Tickets.Add(ticket);
        context.Entry(ticket).Property(t => t.Revision).CurrentValue = 2;
        context.Badges.Add(new Badge { Id = 1, CustomerId = 1, Label = "gold" });
        context.Coupons.Add(new Coupon { Id = 1, CustomerId = 1, Code = "SAVE" });
        context.Stamps.Add(new Stamp(1) { CustomerId = 1, Label = "first" });
    }
}
