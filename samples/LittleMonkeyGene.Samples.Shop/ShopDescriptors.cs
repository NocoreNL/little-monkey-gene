namespace LittleMonkeyGene.Samples.Shop;

/// <summary>
/// The OData descriptor table of <see cref="ShopContext"/>, written by hand as the OData generator will write it.
/// </summary>
public static class ShopDescriptors
{
    /// <summary>
    /// Gets the entity set descriptors, one per <c>DbSet</c>.
    /// </summary>
    public static IReadOnlyList<ODataEntitySet> Sets { get; } =
    [
        new ODataEntitySet<Category>(
            "Categories",
            static () => new Category(),
            [
                new ODataProperty<Category, int>("Id", static e => e.Id, static e => e.Id, static (e, v) => e.Id = v),
                new ODataProperty<Category, string>("Name", static e => e.Name, static e => e.Name, static (e, v) => e.Name = v),
            ],
            [
                new ODataCollection<Category, Product>("Products", static e => e.Products),
            ]),
        new ODataEntitySet<Product>(
            "Products",
            static () => new Product(),
            [
                new ODataProperty<Product, int>("Id", static e => e.Id, static e => e.Id, static (e, v) => e.Id = v),
                new ODataProperty<Product, string>("Name", static e => e.Name, static e => e.Name, static (e, v) => e.Name = v),
                new ODataProperty<Product, double>("Price", static e => e.Price, static e => e.Price, static (e, v) => e.Price = v),
                new ODataProperty<Product, bool>("Discontinued", static e => e.Discontinued, static e => e.Discontinued, static (e, v) => e.Discontinued = v),
                new ODataProperty<Product, ProductStatus>("Status", static e => e.Status, static e => e.Status, static (e, v) => e.Status = v),
                new ODataProperty<Product, int>("TenantId", static e => e.TenantId, static e => e.TenantId, static (e, v) => e.TenantId = v),
                new ODataProperty<Product, int>("CategoryId", static e => e.CategoryId, static e => e.CategoryId, static (e, v) => e.CategoryId = v),
            ],
            [
                new ODataReference<Product, Category>("Category", static e => e.Category),
            ]),
        new ODataEntitySet<Supplier>(
            "Suppliers",
            static () => new Supplier(),
            [
                new ODataProperty<Supplier, string>("Code", static e => e.Code, static e => e.Code, static (e, v) => e.Code = v),
                new ODataProperty<Supplier, string>("Name", static e => e.Name, static e => e.Name, static (e, v) => e.Name = v),
            ],
            []),
        new ODataEntitySet<StockLevel>(
            "StockLevels",
            static () => new StockLevel(),
            [
                new ODataProperty<StockLevel, int>("ProductId", static e => e.ProductId, static e => e.ProductId, static (e, v) => e.ProductId = v),
                new ODataProperty<StockLevel, string>("Warehouse", static e => e.Warehouse, static e => e.Warehouse, static (e, v) => e.Warehouse = v),
                new ODataProperty<StockLevel, int>("Quantity", static e => e.Quantity, static e => e.Quantity, static (e, v) => e.Quantity = v),
            ],
            []),
    ];
}
