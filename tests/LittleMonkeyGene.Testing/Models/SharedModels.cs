using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.Testing.Models;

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
