namespace LittleMonkeyGene.OData.Tests.Models;

/// <summary>
/// The descriptors <see cref="ODataDescriptorBuilder"/> would build from the entity table of <see cref="ShopContext"/>.
/// </summary>
internal static class ShopOData
{
    public static IReadOnlyList<ODataEntitySet> Sets { get; } =
    [
        new ODataEntitySet<Category>(
            "Categories",
            () => new Category(),
            [
                new ODataProperty<Category, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new ODataProperty<Category, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
            ],
            [
                new ODataCollection<Category, Product>("Products", e => e.Products),
            ]),
        new ODataEntitySet<Product>(
            "Products",
            () => new Product(),
            [
                new ODataProperty<Product, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new ODataProperty<Product, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
                new ODataProperty<Product, double>("Price", e => e.Price, e => e.Price, (e, v) => e.Price = v),
                new ODataProperty<Product, ProductStatus>("Status", e => e.Status, e => e.Status, (e, v) => e.Status = v),
                new ODataProperty<Product, int?>("Stock", e => e.Stock, e => e.Stock, (e, v) => e.Stock = v),
                new ODataProperty<Product, bool>("Discontinued", e => e.Discontinued, e => e.Discontinued, (e, v) => e.Discontinued = v),
                new ODataProperty<Product, float>("Rating", e => e.Rating, e => e.Rating, (e, v) => e.Rating = v),
                new ODataProperty<Product, Guid>("Token", e => e.Token, e => e.Token, (e, v) => e.Token = v),
                new ODataProperty<Product, DateTimeOffset>("Created", e => e.Created, e => e.Created, (e, v) => e.Created = v),
                new ODataProperty<Product, int>("CategoryId", e => e.CategoryId, e => e.CategoryId, (e, v) => e.CategoryId = v),
            ],
            [
                new ODataReference<Product, Category>("Category", e => e.Category),
            ]),
    ];

    /// <summary>
    /// Gets the table with no factory for categories, as the generator writes it for an entity type without a
    /// usable parameterless constructor.
    /// </summary>
    public static IReadOnlyList<ODataEntitySet> SetsWithoutCategoryCreate { get; } =
    [
        new ODataEntitySet<Category>(
            "Categories",
            null,
            [
                new ODataProperty<Category, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new ODataProperty<Category, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
            ],
            [
                new ODataCollection<Category, Product>("Products", e => e.Products),
            ]),
        Sets[1],
    ];
}

internal static class StockOData
{
    public static IReadOnlyList<ODataEntitySet> Sets { get; } =
    [
        new ODataEntitySet<StockLevel>(
            "StockLevels",
            () => new StockLevel(),
            [
                new ODataProperty<StockLevel, int>("ProductId", e => e.ProductId, e => e.ProductId, (e, v) => e.ProductId = v),
                new ODataProperty<StockLevel, string>("Warehouse", e => e.Warehouse, e => e.Warehouse, (e, v) => e.Warehouse = v),
                new ODataProperty<StockLevel, int>("Quantity", e => e.Quantity, e => e.Quantity, (e, v) => e.Quantity = v),
            ],
            []),
    ];
}

internal static class SupplierOData
{
    public static IReadOnlyList<ODataEntitySet> Sets { get; } =
    [
        new ODataEntitySet<Supplier>(
            "Suppliers",
            () => new Supplier(),
            [
                new ODataProperty<Supplier, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new ODataProperty<Supplier, Address>("Address", e => e.Address, e => e.Address, (e, v) => e.Address = v),
                new ODataProperty<Supplier, List<Phone>>("Phones", e => e.Phones, e => e.Phones, (e, v) => e.Phones = v),
            ],
            []),
    ];
}

internal static class NoteOData
{
    public static IReadOnlyList<ODataEntitySet> Sets { get; } =
    [
        new ODataEntitySet<Note>(
            "Notes",
            () => new Note(),
            [
                new ODataProperty<Note, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new ODataProperty<Note, string>("Text", e => e.Text, e => e.Text, (e, v) => e.Text = v),
            ],
            []),
    ];
}

internal static class KeylessOData
{
    public static IReadOnlyList<ODataEntitySet> Sets { get; } =
    [
        .. NoteOData.Sets,
        new ODataEntitySet<Report>(
            "Reports",
            () => new Report(),
            [
                new ODataProperty<Report, string>("Title", e => e.Title, e => e.Title, (e, v) => e.Title = v),
            ],
            []),
    ];
}

internal static class LinkOData
{
    public static IReadOnlyList<ODataEntitySet> Sets { get; } =
    [
        new ODataEntitySet<Link>(
            "Links",
            () => new Link(),
            [
                new ODataProperty<Link, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new ODataProperty<Link, Uri>("Target", e => e.Target, e => e.Target, (e, v) => e.Target = v),
            ],
            []),
    ];
}

/// <summary>
/// The key property <see cref="Widget.Code"/> has no descriptor.
/// </summary>
internal static class WidgetOData
{
    public static IReadOnlyList<ODataEntitySet> Sets { get; } =
    [
        new ODataEntitySet<Widget>(
            "Widgets",
            () => new Widget(),
            [
                new ODataProperty<Widget, string>("Label", e => e.Label, e => e.Label, (e, v) => e.Label = v),
            ],
            []),
    ];
}

internal static class ZooOData
{
    public static IReadOnlyList<ODataEntitySet> Sets { get; } =
    [
        new ODataEntitySet<Animal>(
            "Animals",
            () => new Animal(),
            [
                new ODataProperty<Animal, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new ODataProperty<Animal, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
            ],
            []),
    ];
}

internal static class ContainerOData
{
    public static IReadOnlyList<ODataEntitySet> Sets { get; } =
    [
        new ODataEntitySet<Container>(
            "Containers",
            () => new Container(),
            [new ODataProperty<Container, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v)],
            []),
    ];
}

internal static class BoxOData
{
    public static IReadOnlyList<ODataEntitySet> Sets { get; } =
    [
        new ODataEntitySet<Box<int>>(
            "Boxes",
            () => new Box<int>(),
            [new ODataProperty<Box<int>, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v)],
            []),
    ];
}

/// <summary>
/// The descriptors the generator writes for <see cref="KennelContext"/>: the inherited <c>Owner</c> on both
/// <see cref="Pet"/> and <see cref="Hound"/>.
/// </summary>
internal static class KennelOData
{
    public static IReadOnlyList<ODataEntitySet> Sets { get; } =
    [
        new ODataEntitySet<Keeper>(
            "Keepers",
            () => new Keeper(),
            [
                new ODataProperty<Keeper, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
            ],
            [
                new ODataCollection<Keeper, Pet>("Pets", e => e.Pets),
            ]),
        new ODataEntitySet<Pet>(
            "Pets",
            () => new Pet(),
            [
                new ODataProperty<Pet, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new ODataProperty<Pet, int?>("OwnerId", e => e.OwnerId, e => e.OwnerId, (e, v) => e.OwnerId = v),
            ],
            [
                new ODataReference<Pet, Keeper>("Owner", e => e.Owner),
            ]),
        new ODataEntitySet<Hound>(
            "Hounds",
            () => new Hound(),
            [
                new ODataProperty<Hound, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new ODataProperty<Hound, int?>("OwnerId", e => e.OwnerId, e => e.OwnerId, (e, v) => e.OwnerId = v),
                new ODataProperty<Hound, bool>("Barks", e => e.Barks, e => e.Barks, (e, v) => e.Barks = v),
            ],
            [
                new ODataReference<Hound, Keeper>("Owner", e => e.Owner),
            ]),
    ];
}
