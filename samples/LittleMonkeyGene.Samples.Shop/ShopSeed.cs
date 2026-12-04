namespace LittleMonkeyGene.Samples.Shop;

/// <summary>
/// The sample's data: two tenants' products, used by the tests, the smoke tests and <c>--seed</c>. Tenant 2's lantern
/// is in the hidden archive category, so its category navigation answers 204.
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
        context.Products.AddRange(
            new Product { Id = 1, Name = "Hammer", Price = 10.0, TenantId = 1, Category = tools },
            new Product { Id = 2, Name = "Saw", Price = 20.0, Discontinued = true, TenantId = 1, Category = tools },
            new Product { Id = 3, Name = "Drill", Price = 30.0, TenantId = 2, Category = tools },
            new Product { Id = 4, Name = "Lantern", Price = 15.0, TenantId = 2, Category = archive });
        context.Suppliers.AddRange(
            new Supplier { Code = "A/B", Name = "Slash Supplies" },
            new Supplier { Code = "O'Brien", Name = "O'Brien and Sons" });
        context.StockLevels.AddRange(
            new StockLevel { ProductId = 1, Warehouse = "North", Quantity = 5 },
            new StockLevel { ProductId = 1, Warehouse = "South", Quantity = 0 });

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
