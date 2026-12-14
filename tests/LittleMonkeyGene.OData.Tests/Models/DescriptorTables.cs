namespace LittleMonkeyGene.OData.Tests.Models;

/// <summary>
/// The entity sets <see cref="EntitySets"/> builds for OData from the entity table of <see cref="ShopContext"/>.
/// </summary>
internal static class ShopOData
{
    public static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        new EntitySetEntry<Category>(
            "Categories",
            () => new Category(),
            null,
            [
                new PropertyEntry<Category, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Category, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
            ],
            [
                new CollectionEntry<Category, Product>("Products", e => e.Products, e => e.Products),
            ]),
        new EntitySetEntry<Product>(
            "Products",
            () => new Product(),
            null,
            [
                new PropertyEntry<Product, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Product, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
                new PropertyEntry<Product, double>("Price", e => e.Price, e => e.Price, (e, v) => e.Price = v),
                new PropertyEntry<Product, ProductStatus>("Status", e => e.Status, e => e.Status, (e, v) => e.Status = v),
                new PropertyEntry<Product, int?>("Stock", e => e.Stock, e => e.Stock, (e, v) => e.Stock = v),
                new PropertyEntry<Product, bool>("Discontinued", e => e.Discontinued, e => e.Discontinued, (e, v) => e.Discontinued = v),
                new PropertyEntry<Product, float>("Rating", e => e.Rating, e => e.Rating, (e, v) => e.Rating = v),
                new PropertyEntry<Product, Guid>("Token", e => e.Token, e => e.Token, (e, v) => e.Token = v),
                new PropertyEntry<Product, DateTimeOffset>("Created", e => e.Created, e => e.Created, (e, v) => e.Created = v),
                new PropertyEntry<Product, int>("CategoryId", e => e.CategoryId, e => e.CategoryId, (e, v) => e.CategoryId = v),
            ],
            [
                new ReferenceEntry<Product, Category>("Category", e => e.Category, e => e.Category),
            ]),
    ];

    public static IReadOnlyList<EntitySet> Sets { get; } = EntitySets.Build(Entries, ODataProtocol.Instance);

    /// <summary>
    /// Gets the table with no factory for categories, as the generator writes it for an entity type without a
    /// usable parameterless constructor.
    /// </summary>
    public static IReadOnlyList<EntitySetEntry> EntriesWithoutCategoryCreate { get; } =
    [
        new EntitySetEntry<Category>(
            "Categories",
            null,
            null,
            [
                new PropertyEntry<Category, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Category, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
            ],
            [
                new CollectionEntry<Category, Product>("Products", e => e.Products, e => e.Products),
            ]),
        Entries[1],
    ];

    public static IReadOnlyList<EntitySet> SetsWithoutCategoryCreate { get; } = EntitySets.Build(EntriesWithoutCategoryCreate, ODataProtocol.Instance);
}

internal static class StockOData
{
    public static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        new EntitySetEntry<StockLevel>(
            "StockLevels",
            () => new StockLevel(),
            null,
            [
                new PropertyEntry<StockLevel, int>("ProductId", e => e.ProductId, e => e.ProductId, (e, v) => e.ProductId = v),
                new PropertyEntry<StockLevel, string>("Warehouse", e => e.Warehouse, e => e.Warehouse, (e, v) => e.Warehouse = v),
                new PropertyEntry<StockLevel, int>("Quantity", e => e.Quantity, e => e.Quantity, (e, v) => e.Quantity = v),
            ],
            []),
    ];

    public static IReadOnlyList<EntitySet> Sets { get; } = EntitySets.Build(Entries, ODataProtocol.Instance);
}

internal static class SupplierOData
{
    public static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        new EntitySetEntry<Supplier>(
            "Suppliers",
            () => new Supplier(),
            null,
            [
                new PropertyEntry<Supplier, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Supplier, Address>("Address", e => e.Address, e => e.Address, (e, v) => e.Address = v),
                new PropertyEntry<Supplier, List<Phone>>("Phones", e => e.Phones, e => e.Phones, (e, v) => e.Phones = v),
            ],
            []),
    ];

    public static IReadOnlyList<EntitySet> Sets { get; } = EntitySets.Build(Entries, ODataProtocol.Instance);
}

internal static class NoteOData
{
    public static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        new EntitySetEntry<Note>(
            "Notes",
            () => new Note(),
            null,
            [
                new PropertyEntry<Note, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Note, string>("Text", e => e.Text, e => e.Text, (e, v) => e.Text = v),
            ],
            []),
    ];

    public static IReadOnlyList<EntitySet> Sets { get; } = EntitySets.Build(Entries, ODataProtocol.Instance);
}

internal static class KeylessOData
{
    public static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        .. NoteOData.Entries,
        new EntitySetEntry<Report>(
            "Reports",
            () => new Report(),
            null,
            [
                new PropertyEntry<Report, string>("Title", e => e.Title, e => e.Title, (e, v) => e.Title = v),
            ],
            []),
    ];

    public static IReadOnlyList<EntitySet> Sets { get; } = EntitySets.Build(Entries, ODataProtocol.Instance);
}

internal static class LinkOData
{
    public static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        new EntitySetEntry<Link>(
            "Links",
            () => new Link(),
            null,
            [
                new PropertyEntry<Link, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Link, Uri>("Target", e => e.Target, e => e.Target, (e, v) => e.Target = v),
            ],
            []),
    ];

    public static IReadOnlyList<EntitySet> Sets { get; } = EntitySets.Build(Entries, ODataProtocol.Instance);
}

/// <summary>
/// The key property <see cref="Widget.Code"/> has no descriptor.
/// </summary>
internal static class WidgetOData
{
    public static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        new EntitySetEntry<Widget>(
            "Widgets",
            () => new Widget(),
            null,
            [
                new PropertyEntry<Widget, string>("Label", e => e.Label, e => e.Label, (e, v) => e.Label = v),
            ],
            []),
    ];

    public static IReadOnlyList<EntitySet> Sets { get; } = EntitySets.Build(Entries, ODataProtocol.Instance);
}

internal static class ZooOData
{
    public static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        new EntitySetEntry<Animal>(
            "Animals",
            () => new Animal(),
            null,
            [
                new PropertyEntry<Animal, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Animal, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
            ],
            []),
    ];

    public static IReadOnlyList<EntitySet> Sets { get; } = EntitySets.Build(Entries, ODataProtocol.Instance);
}

internal static class ContainerOData
{
    public static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        new EntitySetEntry<Container>(
            "Containers",
            () => new Container(),
            null,
            [new PropertyEntry<Container, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v)],
            []),
    ];

    public static IReadOnlyList<EntitySet> Sets { get; } = EntitySets.Build(Entries, ODataProtocol.Instance);
}

internal static class BoxOData
{
    public static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        new EntitySetEntry<Box<int>>(
            "Boxes",
            () => new Box<int>(),
            null,
            [new PropertyEntry<Box<int>, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v)],
            []),
    ];

    public static IReadOnlyList<EntitySet> Sets { get; } = EntitySets.Build(Entries, ODataProtocol.Instance);
}

/// <summary>
/// The descriptors the generator writes for <see cref="KennelContext"/>: the inherited <c>Owner</c> on both
/// <see cref="Pet"/> and <see cref="Hound"/>.
/// </summary>
internal static class KennelOData
{
    public static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        new EntitySetEntry<Keeper>(
            "Keepers",
            () => new Keeper(),
            null,
            [
                new PropertyEntry<Keeper, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
            ],
            [
                new CollectionEntry<Keeper, Pet>("Pets", e => e.Pets, e => e.Pets),
            ]),
        new EntitySetEntry<Pet>(
            "Pets",
            () => new Pet(),
            null,
            [
                new PropertyEntry<Pet, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Pet, int?>("OwnerId", e => e.OwnerId, e => e.OwnerId, (e, v) => e.OwnerId = v),
            ],
            [
                new ReferenceEntry<Pet, Keeper>("Owner", e => e.Owner, e => e.Owner),
            ]),
        new EntitySetEntry<Hound>(
            "Hounds",
            () => new Hound(),
            null,
            [
                new PropertyEntry<Hound, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Hound, int?>("OwnerId", e => e.OwnerId, e => e.OwnerId, (e, v) => e.OwnerId = v),
                new PropertyEntry<Hound, bool>("Barks", e => e.Barks, e => e.Barks, (e, v) => e.Barks = v),
            ],
            [
                new ReferenceEntry<Hound, Keeper>("Owner", e => e.Owner, e => e.Owner),
            ]),
    ];

    public static IReadOnlyList<EntitySet> Sets { get; } = EntitySets.Build(Entries, ODataProtocol.Instance);
}
