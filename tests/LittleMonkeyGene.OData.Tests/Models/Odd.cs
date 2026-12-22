using LittleMonkeyGene.Testing.Models;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.OData.Tests.Models;

/// <summary>
/// <see cref="Note.Text"/> is ignored by EF, but still has a descriptor.
/// </summary>
public class IgnoredContext(DbContextOptions<IgnoredContext> options) : DbContext(options)
{
    public DbSet<Note> Notes => Set<Note>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<Note>().Ignore(n => n.Text);
}

public class Link
{
    public int Id { get; set; }

    public Uri Target { get; set; } = new("https://example.com");
}

public class LinkContext(DbContextOptions<LinkContext> options) : DbContext(options)
{
    public DbSet<Link> Links => Set<Link>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<Link>().Property(l => l.Target).HasConversion(u => u.ToString(), s => new Uri(s));
}

/// <summary>
/// <see cref="Link.Target"/>, which has no EDM type, is the key.
/// </summary>
public class LinkKeyContext(DbContextOptions<LinkKeyContext> options) : DbContext(options)
{
    public DbSet<Link> Links => Set<Link>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<Link>(link =>
        {
            link.Property(l => l.Target).HasConversion(u => u.ToString(), s => new Uri(s));
            link.HasKey(l => l.Target);
        });
}

/// <summary>
/// An entity type named like the EDM entity container.
/// </summary>
public class Container
{
    public int Id { get; set; }
}

public class ContainerContext(DbContextOptions<ContainerContext> options) : DbContext(options)
{
    public DbSet<Container> Containers => Set<Container>();
}

/// <summary>
/// A generic entity type, whose CLR name (<c>Box`1</c>) is not an EDM identifier.
/// </summary>
public class Box<T>
{
    public int Id { get; set; }
}

public class BoxContext(DbContextOptions<BoxContext> options) : DbContext(options)
{
    public DbSet<Box<int>> Boxes => Set<Box<int>>();
}

public class Keeper
{
    public int Id { get; set; }

    public List<Pet> Pets { get; set; } = [];
}

public class Pet
{
    public int Id { get; set; }

    public int? OwnerId { get; set; }

    public Keeper? Owner { get; set; }
}

public class Hound : Pet
{
    public bool Barks { get; set; }
}

/// <summary>
/// <see cref="Hound"/> derives from <see cref="Pet"/> and has a set of its own, so it inherits <c>Owner</c>.
/// </summary>
public class KennelContext(DbContextOptions<KennelContext> options) : DbContext(options)
{
    public DbSet<Keeper> Keepers => Set<Keeper>();

    public DbSet<Pet> Pets => Set<Pet>();

    public DbSet<Hound> Hounds => Set<Hound>();
}
