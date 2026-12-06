using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.GraphQL.Tests.Models;

public class Note
{
    public int Id { get; set; }

    public string Text { get; set; } = string.Empty;
}

/// <summary>
/// <see cref="Note"/> has a shadow property, <c>ShadowNote</c>, that no descriptor can read.
/// </summary>
public class ShadowContext(DbContextOptions<ShadowContext> options) : DbContext(options)
{
    public DbSet<Note> Notes => Set<Note>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<Note>().Property<string>("ShadowNote");
}

public class Report
{
    public string Title { get; set; } = string.Empty;
}

public class KeylessContext(DbContextOptions<KeylessContext> options) : DbContext(options)
{
    public DbSet<Note> Notes => Set<Note>();

    public DbSet<Report> Reports => Set<Report>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<Report>().HasNoKey();
}

public class Animal
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;
}

public class Dog : Animal
{
    public bool Barks { get; set; }
}

/// <summary>
/// <see cref="Dog"/> is mapped as a derived type of <see cref="Animal"/>, without a set of its own.
/// </summary>
public class ZooContext(DbContextOptions<ZooContext> options) : DbContext(options)
{
    public DbSet<Animal> Animals => Set<Animal>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<Dog>();
}

public class Widget
{
    public string Code { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;
}

public class WidgetContext(DbContextOptions<WidgetContext> options) : DbContext(options)
{
    public DbSet<Widget> Widgets => Set<Widget>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<Widget>().HasKey(w => w.Code);
}

public class Tag
{
    public int Id { get; set; }

    public string Code { get; } = string.Empty;
}

/// <summary>
/// <see cref="Tag.Code"/> is mapped through its backing field, but has no setter.
/// </summary>
public class TagContext(DbContextOptions<TagContext> options) : DbContext(options)
{
    public DbSet<Tag> Tags => Set<Tag>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<Tag>().Property(t => t.Code);
}

/// <summary>
/// A voucher without concurrency, with an ordinary property named like the token field.
/// </summary>
public class Voucher
{
    public int Id { get; set; }

    public string? ConcurrencyToken { get; set; }
}

public class VoucherContext(DbContextOptions<VoucherContext> options) : DbContext(options)
{
    public DbSet<Voucher> Vouchers => Set<Voucher>();
}

public class Book
{
    public int Id { get; set; }

    public int ShelfId { get; set; }
}

public class Shelf
{
    public int Id { get; set; }

    public HashSet<Book> Books { get; set; } = [];
}

/// <summary>
/// <see cref="Shelf.Books"/> is a collection type the projection cannot build.
/// </summary>
public class LibraryContext(DbContextOptions<LibraryContext> options) : DbContext(options)
{
    public DbSet<Shelf> Shelves => Set<Shelf>();

    public DbSet<Book> Books => Set<Book>();
}

public class Person
{
    public int Id { get; set; }
}

/// <summary>
/// An entity type whose lookup field, <c>people</c>, is the list field of <see cref="Person"/>'s set.
/// </summary>
public class People
{
    public int Id { get; set; }
}

public class CrowdContext(DbContextOptions<CrowdContext> options) : DbContext(options)
{
    public DbSet<Person> People => Set<Person>();

    public DbSet<People> Groups => Set<People>();
}

/// <summary>
/// An entity type named like a built-in scalar.
/// </summary>
public class Date
{
    public int Id { get; set; }
}

public class CalendarContext(DbContextOptions<CalendarContext> options) : DbContext(options)
{
    public DbSet<Date> Dates => Set<Date>();
}

public class Crate
{
    public int Id { get; set; }

    public int RackId { get; set; }

    public Rack Rack { get; } = null!;
}

public class Rack
{
    public int Id { get; set; }

    public ICollection<Crate> Crates { get; } = new List<Crate>();
}

/// <summary>
/// Both navigations are get-only, mapped through their backing fields: a projection cannot set them.
/// </summary>
public class StoreContext(DbContextOptions<StoreContext> options) : DbContext(options)
{
    public DbSet<Rack> Racks => Set<Rack>();

    public DbSet<Crate> Crates => Set<Crate>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<Crate>().HasOne(c => c.Rack).WithMany(r => r.Crates).HasForeignKey(c => c.RackId);
}

/// <summary>
/// An entity type named like the page information type every connection shares.
/// </summary>
public class PageInfo
{
    public int Id { get; set; }
}

public class PageInfoContext(DbContextOptions<PageInfoContext> options) : DbContext(options)
{
    public DbSet<PageInfo> Pages => Set<PageInfo>();
}

public class Gadget
{
    public int Id { get; set; }
}

/// <summary>
/// An entity type named like the connection type of the set of <see cref="Gadget"/>.
/// </summary>
public class GadgetsConnection
{
    public int Id { get; set; }
}

public class GadgetContext(DbContextOptions<GadgetContext> options) : DbContext(options)
{
    public DbSet<Gadget> Gadgets => Set<Gadget>();

    public DbSet<GadgetsConnection> Links => Set<GadgetsConnection>();
}

/// <summary>
/// Has members named like the fields of the filter inputs: <c>or</c> on every filter, <c>eq</c> on a reference filter.
/// </summary>
public class Clause
{
    public int Id { get; set; }

    public string Or { get; set; } = string.Empty;

    public string Eq { get; set; } = string.Empty;

    public int? ParentId { get; set; }

    public Clause? Parent { get; set; }
}

public class ClauseContext(DbContextOptions<ClauseContext> options) : DbContext(options)
{
    public DbSet<Clause> Clauses => Set<Clause>();
}

public class Gizmo
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;
}

/// <summary>
/// An entity type named like the insert payload type of <see cref="Gizmo"/>.
/// </summary>
public class CreateGizmoPayload
{
    public int Id { get; set; }
}

public class GizmoContext(DbContextOptions<GizmoContext> options) : DbContext(options)
{
    public DbSet<Gizmo> Gizmos => Set<Gizmo>();

    public DbSet<CreateGizmoPayload> Payloads => Set<CreateGizmoPayload>();
}

/// <summary>
/// Has concurrency and a property named like the token field.
/// </summary>
public class Ticket
{
    public int Id { get; set; }

    public string ConcurrencyToken { get; set; } = string.Empty;

    public int Revision { get; set; }
}

/// <summary>
/// Has concurrency and a navigation named like the token field.
/// </summary>
public class Lane
{
    public int Id { get; set; }

    public int Revision { get; set; }

    public int? ConcurrencyTokenId { get; set; }

    public Ticket? ConcurrencyToken { get; set; }
}

public class ClashContext(DbContextOptions<ClashContext> options) : DbContext(options)
{
    public DbSet<Ticket> Tickets => Set<Ticket>();

    public DbSet<Lane> Lanes => Set<Lane>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Ticket>().Property(t => t.Revision).IsConcurrencyToken();
        modelBuilder.Entity<Lane>().Property(l => l.Revision).IsConcurrencyToken();
        modelBuilder.Entity<Lane>().HasOne(l => l.ConcurrencyToken).WithMany().HasForeignKey(l => l.ConcurrencyTokenId);
    }
}
