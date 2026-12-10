using System.Diagnostics.CodeAnalysis;
using LittleMonkeyGene.Samples.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.Samples.Shop;

/// <summary>
/// Where a product is in its life.
/// </summary>
public enum ProductStatus
{
    /// <summary>
    /// For sale.
    /// </summary>
    Active,

    /// <summary>
    /// No longer sold, and hidden from every read.
    /// </summary>
    Retired,
}

/// <summary>
/// A group of products.
/// </summary>
public class Category
{
    /// <summary>
    /// Gets or sets the key.
    /// </summary>
    public int Id { get; set; }

    /// <summary>
    /// Gets or sets the name.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the products in the category, of every tenant.
    /// </summary>
    public List<Product> Products { get; set; } = [];
}

/// <summary>
/// A product of one tenant.
/// </summary>
public class Product : ITenantOwned
{
    /// <summary>
    /// Gets or sets the key.
    /// </summary>
    public int Id { get; set; }

    /// <summary>
    /// Gets or sets the name.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the price.
    /// </summary>
    public double Price { get; set; }

    /// <summary>
    /// Gets or sets what the product costs the shop, if known. The API hides it (<see cref="ShopContext.ConfigureApi"/>):
    /// no client reads, filters or writes it, while hooks and the host read it through EF Core.
    /// </summary>
    public decimal? CostPrice { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the product is no longer made.
    /// </summary>
    public bool Discontinued { get; set; }

    /// <summary>
    /// Gets or sets where the product is in its life.
    /// </summary>
    public ProductStatus Status { get; set; }

    /// <inheritdoc/>
    public int TenantId { get; set; }

    /// <summary>
    /// Gets or sets the key of the category.
    /// </summary>
    public int CategoryId { get; set; }

    /// <summary>
    /// Gets or sets the category.
    /// </summary>
    public Category Category { get; set; } = null!;

    /// <summary>
    /// Gets or sets the key of the product that replaces this one, if any.
    /// </summary>
    public int? ReplacedById { get; set; }

    /// <summary>
    /// Gets or sets the product that replaces this one: missing when there is none, and hidden when the caller cannot
    /// see it (another tenant's product, or a retired one).
    /// </summary>
    public Product? ReplacedBy { get; set; }

    /// <summary>
    /// Gets or sets the stock of the product, per warehouse.
    /// </summary>
    public List<StockLevel> StockLevels { get; set; } = [];
}

/// <summary>
/// A supplier of one tenant, keyed by a code that may contain any character.
/// </summary>
public class Supplier : ITenantOwned
{
    /// <summary>
    /// Gets or sets the code, the key.
    /// </summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the name.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <inheritdoc/>
    public int TenantId { get; set; }

    /// <summary>
    /// Gets a value indicating whether the supplier is archived: deleted, kept in the database, and hidden from every
    /// read (<see cref="SupplierArchive"/> and <see cref="ArchivedSupplierFilter"/>). It has no public setter, so that
    /// OData and GraphQL cannot write it: only a delete, through its hooks and authorizers, archives a supplier.
    /// </summary>
    public bool Archived { get; private set; }

    /// <summary>
    /// Archives the supplier, which <see cref="SupplierArchive"/> does instead of removing it.
    /// </summary>
    public void Archive() => Archived = true;
}

/// <summary>
/// The stock of one product in one warehouse, keyed by both.
/// </summary>
public class StockLevel
{
    /// <summary>
    /// Gets or sets the key of the product.
    /// </summary>
    public int ProductId { get; set; }

    /// <summary>
    /// Gets or sets the warehouse.
    /// </summary>
    public string Warehouse { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the number of items in stock.
    /// </summary>
    public int Quantity { get; set; }

    /// <summary>
    /// Gets or sets the product. Stock levels belong to no tenant, and the API reaches them only through
    /// <see cref="Product.StockLevels"/>, so a reader sees the stock of the products its filters let it see; this way
    /// back to the product is hidden from the API (<see cref="ShopContext.ConfigureApi"/>).
    /// </summary>
    public Product Product { get; set; } = null!;
}

/// <summary>
/// A record of one update of a product, staged by <see cref="ProductAudit"/> and saved in the update's transaction. The API hides the set (see
/// <see cref="ShopContext.ConfigureApi"/>): no client reads or writes it, and the host reads it through EF Core.
/// </summary>
public class AuditEntry
{
    /// <summary>
    /// Gets or sets the key.
    /// </summary>
    public int Id { get; set; }

    /// <summary>
    /// Gets or sets the key of the product that was updated.
    /// </summary>
    public int ProductId { get; set; }

    /// <summary>
    /// Gets or sets the names of the properties the update changed, in ordinal order and separated by commas.
    /// </summary>
    public string Changed { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the name of the user who made the update, if the caller had one.
    /// </summary>
    public string? User { get; set; }

    /// <summary>
    /// Gets or sets when the update was recorded, in UTC.
    /// </summary>
    public DateTimeOffset At { get; set; }
}

/// <summary>
/// The shop's database. <see cref="ConfigureApi"/> shapes what of it the API exposes.
/// </summary>
[ApiContext]
public partial class ShopContext : DbContext, IConfigureApi<ShopContext>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ShopContext"/> class.
    /// </summary>
    /// <param name="options">The options.</param>
    /// <remarks>
    /// EF Core marks every <see cref="DbContext"/> constructor as needing unreferenced and dynamic code, a blanket
    /// statement that EF as a whole is not trim-safe; EF's own warnings stay visible in the publish log. Passing the
    /// mark on would put it on every generated registration that names this context, so it stops here: a trimmed or
    /// Native AOT build of the sample uses the compiled model (COMPILED_MODEL), which is what EF needs to run there.
    /// </remarks>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "EF's blanket mark; published builds use the compiled model.")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "EF's blanket mark; published builds use the compiled model.")]
    public ShopContext(DbContextOptions<ShopContext> options)
        : base(options)
    {
    }

    /// <summary>
    /// Gets the categories.
    /// </summary>
    public DbSet<Category> Categories => Set<Category>();

    /// <summary>
    /// Gets the products.
    /// </summary>
    public DbSet<Product> Products => Set<Product>();

    /// <summary>
    /// Gets the suppliers.
    /// </summary>
    public DbSet<Supplier> Suppliers => Set<Supplier>();

    /// <summary>
    /// Gets the stock levels.
    /// </summary>
    public DbSet<StockLevel> StockLevels => Set<StockLevel>();

    /// <summary>
    /// Gets the audit trail of product updates, which the API hides.
    /// </summary>
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    /// <summary>
    /// Shapes the API: the audit trail is hidden from every client (<see cref="ProductAudit"/> writes it, the host
    /// reads it through EF Core); so is a product's <see cref="Product.CostPrice"/>; stock levels have no top-level set and are reached through
    /// <see cref="Product.StockLevels"/> only, where the product's filters decide which stock a caller sees, and they
    /// are written by <see cref="RestockAll"/>; and since a stock level is reached through its product, the way back,
    /// <see cref="StockLevel.Product"/>, is hidden.
    /// </summary>
    /// <param name="api">The configuration.</param>
    public static void ConfigureApi(ApiConfiguration<ShopContext> api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api
            .Hide(db => db.AuditEntries)
            .Hide<Product>(p => p.CostPrice)
            .NestedOnly(db => db.StockLevels)
            .Hide<StockLevel>(s => s.Product);
    }

    /// <inheritdoc/>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Supplier>().HasKey(s => s.Code);

        // An explicit precision, so that SQL Server and PostgreSQL store the cost price exactly.
        modelBuilder.Entity<Product>().Property(p => p.CostPrice).HasPrecision(18, 4);

        // A shadow version, so that the class stays free of it: SupplierVersionStamp gives it a new value on every
        // insert and update, and the OData adapter sends it as the supplier's ETag.
        modelBuilder.Entity<Supplier>().Property<Guid>(SupplierVersionStamp.VersionProperty).IsConcurrencyToken();

        // By name: an anonymous-type key selector compiles to Expression.New with members, which the trimmer flags.
        modelBuilder.Entity<StockLevel>().HasKey(nameof(StockLevel.ProductId), nameof(StockLevel.Warehouse));
    }
}
