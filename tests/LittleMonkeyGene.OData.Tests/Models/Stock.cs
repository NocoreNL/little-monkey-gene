using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.OData.Tests.Models;

public class StockLevel
{
    public int ProductId { get; set; }

    public string Warehouse { get; set; } = string.Empty;

    public int Quantity { get; set; }
}

public class StockContext(DbContextOptions<StockContext> options) : DbContext(options)
{
    public DbSet<StockLevel> StockLevels => Set<StockLevel>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<StockLevel>().HasKey(s => new { s.ProductId, s.Warehouse });
}
