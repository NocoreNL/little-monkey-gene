using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.GraphQL.Tests.Models;

[Flags]
public enum Finish
{
    None = 0,
    Matte = 1,
    Gloss = 2,
}

/// <summary>
/// One property of every supported CLR type.
/// </summary>
public class Sample
{
    public int Id { get; set; }

    public long Long { get; set; }

    public short Short { get; set; }

    public byte Byte { get; set; }

    public decimal Decimal { get; set; }

    public double Double { get; set; }

    public float Single { get; set; }

    public bool Bool { get; set; }

    public string Text { get; set; } = string.Empty;

    public Guid Guid { get; set; }

    public DateTimeOffset When { get; set; }

    public DateOnly Day { get; set; }

    public TimeOnly Time { get; set; }

    public TimeSpan Span { get; set; }

    public byte[] Bytes { get; set; } = [];

    public ProductStatus Status { get; set; }

    public int? MaybeInt { get; set; }

    public ProductStatus? MaybeStatus { get; set; }
}

public class SampleContext(DbContextOptions<SampleContext> options) : DbContext(options)
{
    public DbSet<Sample> Samples => Set<Sample>();
}

public class Meeting
{
    public int Id { get; set; }

    public DateTime At { get; set; }

    public DateTime? Until { get; set; }

    public Finish Finish { get; set; }

    public Uri Link { get; set; } = new("https://example.com");
}

/// <summary>
/// <see cref="Meeting"/> has properties of types the GraphQL schema leaves out.
/// </summary>
public class MeetingContext(DbContextOptions<MeetingContext> options) : DbContext(options)
{
    public DbSet<Meeting> Meetings => Set<Meeting>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<Meeting>().Property(m => m.Link).HasConversion(u => u.ToString(), s => new Uri(s));
}

/// <summary>
/// <see cref="Meeting"/> keyed by its <see cref="DateTime"/>, which the GraphQL schema does not support.
/// </summary>
public class TimedMeetingContext(DbContextOptions<TimedMeetingContext> options) : DbContext(options)
{
    public DbSet<Meeting> Meetings => Set<Meeting>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Meeting>().HasKey(m => m.At);
        modelBuilder.Entity<Meeting>().Property(m => m.Link).HasConversion(u => u.ToString(), s => new Uri(s));
    }
}
