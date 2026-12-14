namespace LittleMonkeyGene.GraphQL.Tests.Models;

/// <summary>
/// The descriptors the GraphQL adapter would build from the entity table of <see cref="ShopContext"/>.
/// </summary>
internal static class ShopGraphQL
{
    public static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        new EntitySetEntry<Category>(
            "Categories",
            () => new Category(),
            () => new Category(),
            CategoryProperties,
            [new CollectionEntry<Category, Product>("Products", e => e.Products, e => e.Products)]),
        new EntitySetEntry<Product>(
            "Products",
            () => new Product(),
            () => new Product(),
            [
                new PropertyEntry<Product, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Product, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
                new PropertyEntry<Product, decimal>("Price", e => e.Price, e => e.Price, (e, v) => e.Price = v),
                new PropertyEntry<Product, ProductStatus>("Status", e => e.Status, e => e.Status, (e, v) => e.Status = v),
                new PropertyEntry<Product, int?>("Stock", e => e.Stock, e => e.Stock, (e, v) => e.Stock = v),
                new PropertyEntry<Product, decimal>("Total", e => e.Total, e => e.Total, (e, v) => e.Total = v),
                new PropertyEntry<Product, int>("Version", e => e.Version, e => e.Version, null),
                new PropertyEntry<Product, int>("CategoryId", e => e.CategoryId, e => e.CategoryId, (e, v) => e.CategoryId = v),
            ],
            [
                new ReferenceEntry<Product, Category>("Category", e => e.Category, e => e.Category),
                new CollectionEntry<Product, StockLevel>("StockLevels", e => e.StockLevels, e => e.StockLevels),
            ]),
        new EntitySetEntry<StockLevel>(
            "StockLevels",
            () => new StockLevel(),
            () => new StockLevel(),
            [
                new PropertyEntry<StockLevel, int>("ProductId", e => e.ProductId, e => e.ProductId, (e, v) => e.ProductId = v),
                new PropertyEntry<StockLevel, string>("Warehouse", e => e.Warehouse, e => e.Warehouse, (e, v) => e.Warehouse = v),
                new PropertyEntry<StockLevel, int>("Quantity", e => e.Quantity, e => e.Quantity, (e, v) => e.Quantity = v),
            ],
            [new ReferenceEntry<StockLevel, Product>("Product", e => e.Product, e => e.Product)]),
    ];

    public static IReadOnlyList<EntitySet> Sets { get; } = EntitySets.Build(Entries, GraphQLProtocol.Instance);

    public static EntitySet<Category> Categories => (EntitySet<Category>)Sets[0];

    public static EntitySet<Product> Products => (EntitySet<Product>)Sets[1];

    public static EntitySet<StockLevel> StockLevels => (EntitySet<StockLevel>)Sets[2];

    /// <summary>
    /// Gets the entries with no template for categories, as the generator writes them for an entity type without a
    /// usable parameterless constructor.
    /// </summary>
    public static IReadOnlyList<EntitySetEntry> EntriesWithoutCategoryCreate { get; } =
    [
        new EntitySetEntry<Category>(
            "Categories",
            null,
            null,
            CategoryProperties,
            [new CollectionEntry<Category, Product>("Products", e => e.Products, e => e.Products)]),
        Entries[1],
        Entries[2],
    ];

    public static IReadOnlyList<EntitySet> SetsWithoutCategoryCreate { get; } = EntitySets.Build(EntriesWithoutCategoryCreate, GraphQLProtocol.Instance);

    /// <summary>
    /// Gets the table with a template for stock levels but no factory: they can be read, not inserted. An entry cannot
    /// say this, as <see cref="EntitySets"/> compiles the factory from the template, so this one set is a Core entity
    /// set made by hand, with the properties and navigations of the stock levels of <see cref="Sets"/>.
    /// </summary>
    public static IReadOnlyList<EntitySet> SetsWithoutStockLevelFactory { get; } =
    [
        Categories,
        Products,
        new EntitySet<StockLevel>(
            "StockLevels",
            () => new StockLevel(),
            createInstance: null,
            StockLevels.Properties,
            StockLevels.Navigations),
    ];

    private static IReadOnlyList<PropertyEntry<Category>> CategoryProperties =>
    [
        new PropertyEntry<Category, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
        new PropertyEntry<Category, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
    ];
}

internal static class SampleGraphQL
{
    public static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        new EntitySetEntry<Sample>(
            "Samples",
            () => new Sample(),
            () => new Sample(),
            [
                new PropertyEntry<Sample, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Sample, long>("Long", e => e.Long, e => e.Long, (e, v) => e.Long = v),
                new PropertyEntry<Sample, short>("Short", e => e.Short, e => e.Short, (e, v) => e.Short = v),
                new PropertyEntry<Sample, byte>("Byte", e => e.Byte, e => e.Byte, (e, v) => e.Byte = v),
                new PropertyEntry<Sample, decimal>("Decimal", e => e.Decimal, e => e.Decimal, (e, v) => e.Decimal = v),
                new PropertyEntry<Sample, double>("Double", e => e.Double, e => e.Double, (e, v) => e.Double = v),
                new PropertyEntry<Sample, float>("Single", e => e.Single, e => e.Single, (e, v) => e.Single = v),
                new PropertyEntry<Sample, bool>("Bool", e => e.Bool, e => e.Bool, (e, v) => e.Bool = v),
                new PropertyEntry<Sample, string>("Text", e => e.Text, e => e.Text, (e, v) => e.Text = v),
                new PropertyEntry<Sample, Guid>("Guid", e => e.Guid, e => e.Guid, (e, v) => e.Guid = v),
                new PropertyEntry<Sample, DateTimeOffset>("When", e => e.When, e => e.When, (e, v) => e.When = v),
                new PropertyEntry<Sample, DateOnly>("Day", e => e.Day, e => e.Day, (e, v) => e.Day = v),
                new PropertyEntry<Sample, TimeOnly>("Time", e => e.Time, e => e.Time, (e, v) => e.Time = v),
                new PropertyEntry<Sample, TimeSpan>("Span", e => e.Span, e => e.Span, (e, v) => e.Span = v),
                new PropertyEntry<Sample, byte[]>("Bytes", e => e.Bytes, e => e.Bytes, (e, v) => e.Bytes = v),
                new PropertyEntry<Sample, ProductStatus>("Status", e => e.Status, e => e.Status, (e, v) => e.Status = v),
                new PropertyEntry<Sample, int?>("MaybeInt", e => e.MaybeInt, e => e.MaybeInt, (e, v) => e.MaybeInt = v),
                new PropertyEntry<Sample, ProductStatus?>("MaybeStatus", e => e.MaybeStatus, e => e.MaybeStatus, (e, v) => e.MaybeStatus = v),
            ],
            []),
    ];

    public static IReadOnlyList<EntitySet> Sets { get; } = EntitySets.Build(Entries, GraphQLProtocol.Instance);
}

internal static class MeetingGraphQL
{
    public static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        new EntitySetEntry<Meeting>(
            "Meetings",
            () => new Meeting(),
            () => new Meeting(),
            [
                new PropertyEntry<Meeting, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Meeting, DateTime>("At", e => e.At, e => e.At, (e, v) => e.At = v),
                new PropertyEntry<Meeting, DateTime?>("Until", e => e.Until, e => e.Until, (e, v) => e.Until = v),
                new PropertyEntry<Meeting, Finish>("Finish", e => e.Finish, e => e.Finish, (e, v) => e.Finish = v),
                new PropertyEntry<Meeting, Uri>("Link", e => e.Link, e => e.Link, (e, v) => e.Link = v),
            ],
            []),
    ];

    public static IReadOnlyList<EntitySet> Sets { get; } = EntitySets.Build(Entries, GraphQLProtocol.Instance);
}

internal static class NoteGraphQL
{
    public static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        new EntitySetEntry<Note>(
            "Notes",
            () => new Note(),
            () => new Note(),
            [
                new PropertyEntry<Note, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Note, string>("Text", e => e.Text, e => e.Text, (e, v) => e.Text = v),
            ],
            []),
    ];

    public static IReadOnlyList<EntitySet> Sets { get; } = EntitySets.Build(Entries, GraphQLProtocol.Instance);
}

internal static class KeylessGraphQL
{
    public static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        .. NoteGraphQL.Entries,
        new EntitySetEntry<Report>(
            "Reports",
            () => new Report(),
            () => new Report(),
            [new PropertyEntry<Report, string>("Title", e => e.Title, e => e.Title, (e, v) => e.Title = v)],
            []),
    ];

    public static IReadOnlyList<EntitySet> Sets { get; } = EntitySets.Build(Entries, GraphQLProtocol.Instance);
}

internal static class ZooGraphQL
{
    public static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        new EntitySetEntry<Animal>(
            "Animals",
            () => new Animal(),
            () => new Animal(),
            [
                new PropertyEntry<Animal, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Animal, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
            ],
            []),
    ];

    public static IReadOnlyList<EntitySet> Sets { get; } = EntitySets.Build(Entries, GraphQLProtocol.Instance);
}

/// <summary>
/// The key property <see cref="Widget.Code"/> has no descriptor.
/// </summary>
internal static class WidgetGraphQL
{
    public static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        new EntitySetEntry<Widget>(
            "Widgets",
            () => new Widget(),
            () => new Widget(),
            [new PropertyEntry<Widget, string>("Label", e => e.Label, e => e.Label, (e, v) => e.Label = v)],
            []),
    ];

    public static IReadOnlyList<EntitySet> Sets { get; } = EntitySets.Build(Entries, GraphQLProtocol.Instance);
}

internal static class VoucherGraphQL
{
    public static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        new EntitySetEntry<Voucher>(
            "Vouchers",
            () => new Voucher(),
            () => new Voucher(),
            [
                new PropertyEntry<Voucher, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Voucher, string?>("ConcurrencyToken", e => e.ConcurrencyToken, e => e.ConcurrencyToken, (e, v) => e.ConcurrencyToken = v),
            ],
            []),
    ];

    public static IReadOnlyList<EntitySet> Sets { get; } = EntitySets.Build(Entries, GraphQLProtocol.Instance);
}

internal static class TagGraphQL
{
    public static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        new EntitySetEntry<Tag>(
            "Tags",
            () => new Tag(),
            () => new Tag(),
            [
                new PropertyEntry<Tag, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Tag, string>("Code", e => e.Code, e => e.Code, null),
            ],
            []),
    ];

    public static IReadOnlyList<EntitySet> Sets { get; } = EntitySets.Build(Entries, GraphQLProtocol.Instance);
}

internal static class LibraryGraphQL
{
    public static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        new EntitySetEntry<Shelf>(
            "Shelves",
            () => new Shelf(),
            () => new Shelf(),
            [new PropertyEntry<Shelf, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v)],
            [new CollectionEntry<Shelf, Book>("Books", e => e.Books, e => e.Books)]),
        new EntitySetEntry<Book>(
            "Books",
            () => new Book(),
            () => new Book(),
            [
                new PropertyEntry<Book, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Book, int>("ShelfId", e => e.ShelfId, e => e.ShelfId, (e, v) => e.ShelfId = v),
            ],
            []),
    ];

    public static IReadOnlyList<EntitySet> Sets { get; } = EntitySets.Build(Entries, GraphQLProtocol.Instance);
}

internal static class CrowdGraphQL
{
    public static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        new EntitySetEntry<Person>(
            "People",
            () => new Person(),
            () => new Person(),
            [new PropertyEntry<Person, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v)],
            []),
        new EntitySetEntry<People>(
            "Groups",
            () => new People(),
            () => new People(),
            [new PropertyEntry<People, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v)],
            []),
    ];

    public static IReadOnlyList<EntitySet> Sets { get; } = EntitySets.Build(Entries, GraphQLProtocol.Instance);
}

internal static class CalendarGraphQL
{
    public static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        new EntitySetEntry<Date>(
            "Dates",
            () => new Date(),
            () => new Date(),
            [new PropertyEntry<Date, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v)],
            []),
    ];

    public static IReadOnlyList<EntitySet> Sets { get; } = EntitySets.Build(Entries, GraphQLProtocol.Instance);
}

internal static class SupplierGraphQL
{
    public static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        new EntitySetEntry<Supplier>(
            "Suppliers",
            () => new Supplier(),
            () => new Supplier(),
            [
                new PropertyEntry<Supplier, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Supplier, Address>("Address", e => e.Address, e => e.Address, (e, v) => e.Address = v),
                new PropertyEntry<Supplier, List<Phone>>("Phones", e => e.Phones, e => e.Phones, (e, v) => e.Phones = v),
            ],
            []),
    ];

    public static IReadOnlyList<EntitySet> Sets { get; } = EntitySets.Build(Entries, GraphQLProtocol.Instance);
}

internal static class StoreGraphQL
{
    public static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        new EntitySetEntry<Rack>(
            "Racks",
            () => new Rack(),
            () => new Rack(),
            [new PropertyEntry<Rack, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v)],
            [new CollectionEntry<Rack, Crate>("Crates", e => e.Crates, e => e.Crates)]),
        new EntitySetEntry<Crate>(
            "Crates",
            () => new Crate(),
            () => new Crate(),
            [
                new PropertyEntry<Crate, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Crate, int>("RackId", e => e.RackId, e => e.RackId, (e, v) => e.RackId = v),
            ],
            [new ReferenceEntry<Crate, Rack>("Rack", e => e.Rack, e => e.Rack)]),
    ];

    public static IReadOnlyList<EntitySet> Sets { get; } = EntitySets.Build(Entries, GraphQLProtocol.Instance);
}

internal static class PageInfoGraphQL
{
    public static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        new EntitySetEntry<PageInfo>(
            "Pages",
            () => new PageInfo(),
            () => new PageInfo(),
            [new PropertyEntry<PageInfo, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v)],
            []),
    ];

    public static IReadOnlyList<EntitySet> Sets { get; } = EntitySets.Build(Entries, GraphQLProtocol.Instance);
}

internal static class GadgetGraphQL
{
    public static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        new EntitySetEntry<Gadget>(
            "Gadgets",
            () => new Gadget(),
            () => new Gadget(),
            [new PropertyEntry<Gadget, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v)],
            []),
        new EntitySetEntry<GadgetsConnection>(
            "Links",
            () => new GadgetsConnection(),
            () => new GadgetsConnection(),
            [new PropertyEntry<GadgetsConnection, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v)],
            []),
    ];

    public static IReadOnlyList<EntitySet> Sets { get; } = EntitySets.Build(Entries, GraphQLProtocol.Instance);
}

internal static class ClauseGraphQL
{
    public static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        new EntitySetEntry<Clause>(
            "Clauses",
            () => new Clause(),
            () => new Clause(),
            [
                new PropertyEntry<Clause, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Clause, string>("Or", e => e.Or, e => e.Or, (e, v) => e.Or = v),
                new PropertyEntry<Clause, string>("Eq", e => e.Eq, e => e.Eq, (e, v) => e.Eq = v),
                new PropertyEntry<Clause, int?>("ParentId", e => e.ParentId, e => e.ParentId, (e, v) => e.ParentId = v),
            ],
            [new ReferenceEntry<Clause, Clause>("Parent", e => e.Parent, e => e.Parent)]),
    ];

    public static IReadOnlyList<EntitySet> Sets { get; } = EntitySets.Build(Entries, GraphQLProtocol.Instance);
}

internal static class GizmoGraphQL
{
    public static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        new EntitySetEntry<Gizmo>(
            "Gizmos",
            () => new Gizmo(),
            () => new Gizmo(),
            [
                new PropertyEntry<Gizmo, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Gizmo, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
            ],
            []),
        new EntitySetEntry<CreateGizmoPayload>(
            "Payloads",
            () => new CreateGizmoPayload(),
            () => new CreateGizmoPayload(),
            [new PropertyEntry<CreateGizmoPayload, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v)],
            []),
    ];

    public static IReadOnlyList<EntitySet> Sets { get; } = EntitySets.Build(Entries, GraphQLProtocol.Instance);
}

/// <summary>
/// The descriptors the GraphQL adapter would build for <see cref="BlogContext"/>: a skip navigation is a
/// collection of the other entity type like any other.
/// </summary>
internal static class BlogGraphQL
{
    public static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        new EntitySetEntry<Article>(
            "Articles",
            () => new Article(),
            () => new Article(),
            [
                new PropertyEntry<Article, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Article, string>("Title", e => e.Title, e => e.Title, (e, v) => e.Title = v),
                new PropertyEntry<Article, bool>("Draft", e => e.Draft, e => e.Draft, (e, v) => e.Draft = v),
            ],
            [new CollectionEntry<Article, Topic>("Topics", e => e.Topics, e => e.Topics)]),
        new EntitySetEntry<Topic>(
            "Topics",
            () => new Topic(),
            () => new Topic(),
            [
                new PropertyEntry<Topic, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Topic, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
                new PropertyEntry<Topic, bool>("Hidden", e => e.Hidden, e => e.Hidden, (e, v) => e.Hidden = v),
            ],
            [new CollectionEntry<Topic, Article>("Articles", e => e.Articles, e => e.Articles)]),
    ];

    public static IReadOnlyList<EntitySet> Sets { get; } = EntitySets.Build(Entries, GraphQLProtocol.Instance);
}

/// <summary>
/// The descriptors for <see cref="ClashContext"/>: one table exposes the property <c>Ticket.ConcurrencyToken</c>, the
/// other leaves it out and exposes the navigation <c>Lane.ConcurrencyToken</c>.
/// </summary>
internal static class ClashGraphQL
{
    public static IReadOnlyList<EntitySetEntry> PropertyEntries { get; } =
    [
        new EntitySetEntry<Ticket>(
            "Tickets",
            () => new Ticket(),
            () => new Ticket(),
            [
                new PropertyEntry<Ticket, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Ticket, string>("ConcurrencyToken", e => e.ConcurrencyToken, e => e.ConcurrencyToken, (e, v) => e.ConcurrencyToken = v),
                new PropertyEntry<Ticket, int>("Revision", e => e.Revision, e => e.Revision, (e, v) => e.Revision = v),
            ],
            []),
    ];

    public static IReadOnlyList<EntitySet> PropertySets { get; } = EntitySets.Build(PropertyEntries, GraphQLProtocol.Instance);

    public static IReadOnlyList<EntitySetEntry> NavigationEntries { get; } =
    [
        new EntitySetEntry<Ticket>(
            "Tickets",
            () => new Ticket(),
            () => new Ticket(),
            [
                new PropertyEntry<Ticket, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Ticket, int>("Revision", e => e.Revision, e => e.Revision, (e, v) => e.Revision = v),
            ],
            []),
        new EntitySetEntry<Lane>(
            "Lanes",
            () => new Lane(),
            () => new Lane(),
            [
                new PropertyEntry<Lane, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Lane, int>("Revision", e => e.Revision, e => e.Revision, (e, v) => e.Revision = v),
                new PropertyEntry<Lane, int?>("ConcurrencyTokenId", e => e.ConcurrencyTokenId, e => e.ConcurrencyTokenId, (e, v) => e.ConcurrencyTokenId = v),
            ],
            [new ReferenceEntry<Lane, Ticket>("ConcurrencyToken", e => e.ConcurrencyToken, e => e.ConcurrencyToken)]),
    ];

    public static IReadOnlyList<EntitySet> NavigationSets { get; } = EntitySets.Build(NavigationEntries, GraphQLProtocol.Instance);
}
