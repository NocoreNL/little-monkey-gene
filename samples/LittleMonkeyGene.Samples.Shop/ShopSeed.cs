namespace LittleMonkeyGene.Samples.Shop;

/// <summary>
/// The sample's data: two tenants' products and tenant 1's suppliers, used by the tests, the smoke tests and
/// <c>--seed</c>. Tenant 2's lantern is in the hidden archive category, so its category navigation answers 204.
/// Tenant 1's rake is retired, so nobody sees it, but a stock level points at it.
/// </summary>
public static class ShopSeed
{
    /// <summary>
    /// The number of extra products <c>--seed</c> gives tenant 1, so that tenant 1 sees 250 products and paging has
    /// three pages.
    /// </summary>
    public const int SmokeBulkProducts = 248;

    /// <summary>
    /// Adds the sample's data to <paramref name="context"/>; the caller saves it.
    /// </summary>
    /// <param name="context">The context, on an empty database.</param>
    /// <param name="bulkProducts">
    /// How many more products to give tenant 1: the first 200 are named <c>Bulk001</c> onwards and cost 1, the rest are
    /// named <c>Spare</c> and cost 2. With 248, tenant 1 sees exactly 250 products.
    /// </param>
    public static void Add(ShopContext context, int bulkProducts)
    {
        ArgumentNullException.ThrowIfNull(context);
        var tools = new Category { Id = 1, Name = "Tools" };
        var garden = new Category { Id = 2, Name = "Garden" };
        var archive = new Category { Id = 3, Name = ArchivedCategoryFilter.ArchiveName };
        context.Categories.AddRange(tools, garden, archive);

        // The cost prices are hidden from the API (ShopContext.ConfigureApi), and distinctive, so that a test can search
        // a response for them; the bulk products have none.
        var hammer = new Product { Id = 1, Name = "Hammer", Price = 10.0, CostPrice = 6.4271m, TenantId = 1, Category = tools };
        var saw = new Product { Id = 2, Name = "Saw", Price = 20.0, CostPrice = 13.5829m, Discontinued = true, TenantId = 1, Category = tools };
        var drill = new Product { Id = 3, Name = "Drill", Price = 30.0, CostPrice = 21.7163m, TenantId = 2, Category = tools };
        var lantern = new Product { Id = 4, Name = "Lantern", Price = 15.0, CostPrice = 9.3517m, TenantId = 2, Category = archive };
        var rake = new Product { Id = 50, Name = "Rake", Price = 8.0, CostPrice = 4.8293m, Status = ProductStatus.Retired, TenantId = 1, Category = garden };

        // ReplacedBy, an optional reference: the hammer has none (missing); the saw's is the drill, which tenant 1
        // cannot see (hidden); the lantern's is the drill, which tenant 2 can see.
        saw.ReplacedBy = drill;
        lantern.ReplacedBy = drill;
        context.Products.AddRange(hammer, saw, drill, lantern, rake);
        Supplier[] suppliers =
        [
            new Supplier { Code = "A/B", Name = "Slash Supplies", TenantId = 1 },
            new Supplier { Code = "O'Brien", Name = "O'Brien and Sons", TenantId = 1 },
        ];
        context.Suppliers.AddRange(suppliers);

        // The seed bypasses SupplierVersionStamp, so it gives each supplier its first version itself.
        foreach (var supplier in suppliers)
        {
            context.Entry(supplier).Property(SupplierVersionStamp.VersionProperty).CurrentValue = Guid.NewGuid();
        }

        // Stock in two warehouses. Stock levels belong to no tenant, and the API reaches them only through their
        // product, so a caller sees the stock of the products it sees: the hammer and the saw for tenant 1, the drill
        // and the lantern for tenant 2, and the retired rake's for nobody. The lantern's category is the hidden archive.
        context.StockLevels.AddRange(
            new StockLevel { Product = hammer, Warehouse = "North", Quantity = 5 },
            new StockLevel { Product = hammer, Warehouse = "South", Quantity = 0 },
            new StockLevel { Product = saw, Warehouse = "North", Quantity = 3 },
            new StockLevel { Product = drill, Warehouse = "North", Quantity = 2 },
            new StockLevel { Product = lantern, Warehouse = "South", Quantity = 8 },
            new StockLevel { Product = rake, Warehouse = "South", Quantity = 4 });

        for (var i = 1; i <= bulkProducts; i++)
        {
            var bulk = i <= 200;
            context.Products.Add(new Product
            {
                Id = 100 + i,
                Name = bulk ? $"Bulk{i:D3}" : $"Spare{i:D3}",
                Price = bulk ? 1.0 : 2.0,
                TenantId = 1,
                Category = tools,
            });
        }
    }
}
