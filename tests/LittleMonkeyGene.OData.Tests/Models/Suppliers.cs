using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.OData.Tests.Models;

public class Address
{
    public string Street { get; set; } = string.Empty;

    public string? City { get; set; }
}

public class Phone
{
    public string Number { get; set; } = string.Empty;
}

public class Supplier
{
    public int Id { get; set; }

    public Address Address { get; set; } = new();

    public List<Phone> Phones { get; set; } = [];
}

/// <summary>
/// A supplier with an owned reference only.
/// </summary>
public class SupplierContext(DbContextOptions<SupplierContext> options) : DbContext(options)
{
    public DbSet<Supplier> Suppliers => Set<Supplier>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<Supplier>(supplier =>
        {
            supplier.OwnsOne(s => s.Address);
            supplier.Ignore(s => s.Phones);
        });
}

/// <summary>
/// A supplier with an owned collection.
/// </summary>
public class PhoneBookContext(DbContextOptions<PhoneBookContext> options) : DbContext(options)
{
    public DbSet<Supplier> Suppliers => Set<Supplier>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<Supplier>(supplier =>
        {
            supplier.Ignore(s => s.Address);
            supplier.OwnsMany(s => s.Phones);
        });
}
