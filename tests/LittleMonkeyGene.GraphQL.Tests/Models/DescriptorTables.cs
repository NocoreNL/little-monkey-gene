namespace LittleMonkeyGene.GraphQL.Tests.Models;

/// <summary>
/// The descriptors the GraphQL adapter would build from the entity table of <see cref="ShopContext"/>.
/// </summary>
internal static class ShopGraphQL
{
    public static GraphQLEntitySet<Category> Categories { get; } = new(
        "Categories",
        () => new Category(),
        () => new Category(),
        CategoryProperties,
        [new GraphQLCollection<Category, Product>("Products", e => e.Products, e => e.Products)]);

    public static GraphQLEntitySet<Product> Products { get; } = new(
        "Products",
        () => new Product(),
        () => new Product(),
        [
            new GraphQLProperty<Product, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
            new GraphQLProperty<Product, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
            new GraphQLProperty<Product, decimal>("Price", e => e.Price, e => e.Price, (e, v) => e.Price = v),
            new GraphQLProperty<Product, ProductStatus>("Status", e => e.Status, e => e.Status, (e, v) => e.Status = v),
            new GraphQLProperty<Product, int?>("Stock", e => e.Stock, e => e.Stock, (e, v) => e.Stock = v),
            new GraphQLProperty<Product, decimal>("Total", e => e.Total, e => e.Total, (e, v) => e.Total = v),
            new GraphQLProperty<Product, int>("Version", e => e.Version, e => e.Version, null),
            new GraphQLProperty<Product, int>("CategoryId", e => e.CategoryId, e => e.CategoryId, (e, v) => e.CategoryId = v),
        ],
        [
            new GraphQLReference<Product, Category>("Category", e => e.Category, e => e.Category),
            new GraphQLCollection<Product, StockLevel>("StockLevels", e => e.StockLevels, e => e.StockLevels),
        ]);

    public static GraphQLEntitySet<StockLevel> StockLevels { get; } = new(
        "StockLevels",
        () => new StockLevel(),
        () => new StockLevel(),
        [
            new GraphQLProperty<StockLevel, int>("ProductId", e => e.ProductId, e => e.ProductId, (e, v) => e.ProductId = v),
            new GraphQLProperty<StockLevel, string>("Warehouse", e => e.Warehouse, e => e.Warehouse, (e, v) => e.Warehouse = v),
            new GraphQLProperty<StockLevel, int>("Quantity", e => e.Quantity, e => e.Quantity, (e, v) => e.Quantity = v),
        ],
        [new GraphQLReference<StockLevel, Product>("Product", e => e.Product, e => e.Product)]);

    public static IReadOnlyList<GraphQLEntitySet> Sets { get; } = [Categories, Products, StockLevels];

    /// <summary>
    /// Gets the table with no template for categories, as the generator writes it for an entity type without a
    /// usable parameterless constructor.
    /// </summary>
    public static IReadOnlyList<GraphQLEntitySet> SetsWithoutCategoryCreate { get; } =
    [
        new GraphQLEntitySet<Category>(
            "Categories",
            null,
            null,
            CategoryProperties,
            [new GraphQLCollection<Category, Product>("Products", e => e.Products, e => e.Products)]),
        Products,
        StockLevels,
    ];

    /// <summary>
    /// Gets the table with a template for stock levels but no factory: they can be read, not inserted.
    /// </summary>
    public static IReadOnlyList<GraphQLEntitySet> SetsWithoutStockLevelFactory { get; } =
    [
        Categories,
        Products,
        new GraphQLEntitySet<StockLevel>(
            "StockLevels",
            () => new StockLevel(),
            null,
            StockLevels.Properties,
            StockLevels.Navigations),
    ];

    private static IReadOnlyList<GraphQLProperty<Category>> CategoryProperties =>
    [
        new GraphQLProperty<Category, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
        new GraphQLProperty<Category, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
    ];
}

internal static class SampleGraphQL
{
    public static IReadOnlyList<GraphQLEntitySet> Sets { get; } =
    [
        new GraphQLEntitySet<Sample>(
            "Samples",
            () => new Sample(),
            () => new Sample(),
            [
                new GraphQLProperty<Sample, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new GraphQLProperty<Sample, long>("Long", e => e.Long, e => e.Long, (e, v) => e.Long = v),
                new GraphQLProperty<Sample, short>("Short", e => e.Short, e => e.Short, (e, v) => e.Short = v),
                new GraphQLProperty<Sample, byte>("Byte", e => e.Byte, e => e.Byte, (e, v) => e.Byte = v),
                new GraphQLProperty<Sample, decimal>("Decimal", e => e.Decimal, e => e.Decimal, (e, v) => e.Decimal = v),
                new GraphQLProperty<Sample, double>("Double", e => e.Double, e => e.Double, (e, v) => e.Double = v),
                new GraphQLProperty<Sample, float>("Single", e => e.Single, e => e.Single, (e, v) => e.Single = v),
                new GraphQLProperty<Sample, bool>("Bool", e => e.Bool, e => e.Bool, (e, v) => e.Bool = v),
                new GraphQLProperty<Sample, string>("Text", e => e.Text, e => e.Text, (e, v) => e.Text = v),
                new GraphQLProperty<Sample, Guid>("Guid", e => e.Guid, e => e.Guid, (e, v) => e.Guid = v),
                new GraphQLProperty<Sample, DateTimeOffset>("When", e => e.When, e => e.When, (e, v) => e.When = v),
                new GraphQLProperty<Sample, DateOnly>("Day", e => e.Day, e => e.Day, (e, v) => e.Day = v),
                new GraphQLProperty<Sample, TimeOnly>("Time", e => e.Time, e => e.Time, (e, v) => e.Time = v),
                new GraphQLProperty<Sample, TimeSpan>("Span", e => e.Span, e => e.Span, (e, v) => e.Span = v),
                new GraphQLProperty<Sample, byte[]>("Bytes", e => e.Bytes, e => e.Bytes, (e, v) => e.Bytes = v),
                new GraphQLProperty<Sample, ProductStatus>("Status", e => e.Status, e => e.Status, (e, v) => e.Status = v),
                new GraphQLProperty<Sample, int?>("MaybeInt", e => e.MaybeInt, e => e.MaybeInt, (e, v) => e.MaybeInt = v),
                new GraphQLProperty<Sample, ProductStatus?>("MaybeStatus", e => e.MaybeStatus, e => e.MaybeStatus, (e, v) => e.MaybeStatus = v),
            ],
            []),
    ];
}

internal static class MeetingGraphQL
{
    public static IReadOnlyList<GraphQLEntitySet> Sets { get; } =
    [
        new GraphQLEntitySet<Meeting>(
            "Meetings",
            () => new Meeting(),
            () => new Meeting(),
            [
                new GraphQLProperty<Meeting, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new GraphQLProperty<Meeting, DateTime>("At", e => e.At, e => e.At, (e, v) => e.At = v),
                new GraphQLProperty<Meeting, DateTime?>("Until", e => e.Until, e => e.Until, (e, v) => e.Until = v),
                new GraphQLProperty<Meeting, Finish>("Finish", e => e.Finish, e => e.Finish, (e, v) => e.Finish = v),
                new GraphQLProperty<Meeting, Uri>("Link", e => e.Link, e => e.Link, (e, v) => e.Link = v),
            ],
            []),
    ];
}

internal static class NoteGraphQL
{
    public static IReadOnlyList<GraphQLEntitySet> Sets { get; } =
    [
        new GraphQLEntitySet<Note>(
            "Notes",
            () => new Note(),
            () => new Note(),
            [
                new GraphQLProperty<Note, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new GraphQLProperty<Note, string>("Text", e => e.Text, e => e.Text, (e, v) => e.Text = v),
            ],
            []),
    ];
}

internal static class KeylessGraphQL
{
    public static IReadOnlyList<GraphQLEntitySet> Sets { get; } =
    [
        .. NoteGraphQL.Sets,
        new GraphQLEntitySet<Report>(
            "Reports",
            () => new Report(),
            () => new Report(),
            [new GraphQLProperty<Report, string>("Title", e => e.Title, e => e.Title, (e, v) => e.Title = v)],
            []),
    ];
}

internal static class ZooGraphQL
{
    public static IReadOnlyList<GraphQLEntitySet> Sets { get; } =
    [
        new GraphQLEntitySet<Animal>(
            "Animals",
            () => new Animal(),
            () => new Animal(),
            [
                new GraphQLProperty<Animal, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new GraphQLProperty<Animal, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
            ],
            []),
    ];
}

/// <summary>
/// The key property <see cref="Widget.Code"/> has no descriptor.
/// </summary>
internal static class WidgetGraphQL
{
    public static IReadOnlyList<GraphQLEntitySet> Sets { get; } =
    [
        new GraphQLEntitySet<Widget>(
            "Widgets",
            () => new Widget(),
            () => new Widget(),
            [new GraphQLProperty<Widget, string>("Label", e => e.Label, e => e.Label, (e, v) => e.Label = v)],
            []),
    ];
}

internal static class VoucherGraphQL
{
    public static IReadOnlyList<GraphQLEntitySet> Sets { get; } =
    [
        new GraphQLEntitySet<Voucher>(
            "Vouchers",
            () => new Voucher(),
            () => new Voucher(),
            [
                new GraphQLProperty<Voucher, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new GraphQLProperty<Voucher, string?>("ConcurrencyToken", e => e.ConcurrencyToken, e => e.ConcurrencyToken, (e, v) => e.ConcurrencyToken = v),
            ],
            []),
    ];
}

internal static class TagGraphQL
{
    public static IReadOnlyList<GraphQLEntitySet> Sets { get; } =
    [
        new GraphQLEntitySet<Tag>(
            "Tags",
            () => new Tag(),
            () => new Tag(),
            [
                new GraphQLProperty<Tag, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new GraphQLProperty<Tag, string>("Code", e => e.Code, e => e.Code, null),
            ],
            []),
    ];
}

internal static class LibraryGraphQL
{
    public static IReadOnlyList<GraphQLEntitySet> Sets { get; } =
    [
        new GraphQLEntitySet<Shelf>(
            "Shelves",
            () => new Shelf(),
            () => new Shelf(),
            [new GraphQLProperty<Shelf, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v)],
            [new GraphQLCollection<Shelf, Book>("Books", e => e.Books, e => e.Books)]),
        new GraphQLEntitySet<Book>(
            "Books",
            () => new Book(),
            () => new Book(),
            [
                new GraphQLProperty<Book, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new GraphQLProperty<Book, int>("ShelfId", e => e.ShelfId, e => e.ShelfId, (e, v) => e.ShelfId = v),
            ],
            []),
    ];
}

internal static class CrowdGraphQL
{
    public static IReadOnlyList<GraphQLEntitySet> Sets { get; } =
    [
        new GraphQLEntitySet<Person>(
            "People",
            () => new Person(),
            () => new Person(),
            [new GraphQLProperty<Person, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v)],
            []),
        new GraphQLEntitySet<People>(
            "Groups",
            () => new People(),
            () => new People(),
            [new GraphQLProperty<People, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v)],
            []),
    ];
}

internal static class CalendarGraphQL
{
    public static IReadOnlyList<GraphQLEntitySet> Sets { get; } =
    [
        new GraphQLEntitySet<Date>(
            "Dates",
            () => new Date(),
            () => new Date(),
            [new GraphQLProperty<Date, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v)],
            []),
    ];
}

internal static class SupplierGraphQL
{
    public static IReadOnlyList<GraphQLEntitySet> Sets { get; } =
    [
        new GraphQLEntitySet<Supplier>(
            "Suppliers",
            () => new Supplier(),
            () => new Supplier(),
            [
                new GraphQLProperty<Supplier, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new GraphQLProperty<Supplier, Address>("Address", e => e.Address, e => e.Address, (e, v) => e.Address = v),
                new GraphQLProperty<Supplier, List<Phone>>("Phones", e => e.Phones, e => e.Phones, (e, v) => e.Phones = v),
            ],
            []),
    ];
}

internal static class StoreGraphQL
{
    public static IReadOnlyList<GraphQLEntitySet> Sets { get; } =
    [
        new GraphQLEntitySet<Rack>(
            "Racks",
            () => new Rack(),
            () => new Rack(),
            [new GraphQLProperty<Rack, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v)],
            [new GraphQLCollection<Rack, Crate>("Crates", e => e.Crates, e => e.Crates)]),
        new GraphQLEntitySet<Crate>(
            "Crates",
            () => new Crate(),
            () => new Crate(),
            [
                new GraphQLProperty<Crate, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new GraphQLProperty<Crate, int>("RackId", e => e.RackId, e => e.RackId, (e, v) => e.RackId = v),
            ],
            [new GraphQLReference<Crate, Rack>("Rack", e => e.Rack, e => e.Rack)]),
    ];
}

internal static class PageInfoGraphQL
{
    public static IReadOnlyList<GraphQLEntitySet> Sets { get; } =
    [
        new GraphQLEntitySet<PageInfo>(
            "Pages",
            () => new PageInfo(),
            () => new PageInfo(),
            [new GraphQLProperty<PageInfo, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v)],
            []),
    ];
}

internal static class GadgetGraphQL
{
    public static IReadOnlyList<GraphQLEntitySet> Sets { get; } =
    [
        new GraphQLEntitySet<Gadget>(
            "Gadgets",
            () => new Gadget(),
            () => new Gadget(),
            [new GraphQLProperty<Gadget, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v)],
            []),
        new GraphQLEntitySet<GadgetsConnection>(
            "Links",
            () => new GadgetsConnection(),
            () => new GadgetsConnection(),
            [new GraphQLProperty<GadgetsConnection, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v)],
            []),
    ];
}

internal static class ClauseGraphQL
{
    public static IReadOnlyList<GraphQLEntitySet> Sets { get; } =
    [
        new GraphQLEntitySet<Clause>(
            "Clauses",
            () => new Clause(),
            () => new Clause(),
            [
                new GraphQLProperty<Clause, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new GraphQLProperty<Clause, string>("Or", e => e.Or, e => e.Or, (e, v) => e.Or = v),
                new GraphQLProperty<Clause, string>("Eq", e => e.Eq, e => e.Eq, (e, v) => e.Eq = v),
                new GraphQLProperty<Clause, int?>("ParentId", e => e.ParentId, e => e.ParentId, (e, v) => e.ParentId = v),
            ],
            [new GraphQLReference<Clause, Clause>("Parent", e => e.Parent, e => e.Parent)]),
    ];
}

internal static class GizmoGraphQL
{
    public static IReadOnlyList<GraphQLEntitySet> Sets { get; } =
    [
        new GraphQLEntitySet<Gizmo>(
            "Gizmos",
            () => new Gizmo(),
            () => new Gizmo(),
            [
                new GraphQLProperty<Gizmo, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new GraphQLProperty<Gizmo, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
            ],
            []),
        new GraphQLEntitySet<CreateGizmoPayload>(
            "Payloads",
            () => new CreateGizmoPayload(),
            () => new CreateGizmoPayload(),
            [new GraphQLProperty<CreateGizmoPayload, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v)],
            []),
    ];
}

/// <summary>
/// The descriptors the GraphQL adapter would build for <see cref="BlogContext"/>: a skip navigation is a
/// collection of the other entity type like any other.
/// </summary>
internal static class BlogGraphQL
{
    public static IReadOnlyList<GraphQLEntitySet> Sets { get; } =
    [
        new GraphQLEntitySet<Article>(
            "Articles",
            () => new Article(),
            () => new Article(),
            [
                new GraphQLProperty<Article, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new GraphQLProperty<Article, string>("Title", e => e.Title, e => e.Title, (e, v) => e.Title = v),
                new GraphQLProperty<Article, bool>("Draft", e => e.Draft, e => e.Draft, (e, v) => e.Draft = v),
            ],
            [new GraphQLCollection<Article, Topic>("Topics", e => e.Topics, e => e.Topics)]),
        new GraphQLEntitySet<Topic>(
            "Topics",
            () => new Topic(),
            () => new Topic(),
            [
                new GraphQLProperty<Topic, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new GraphQLProperty<Topic, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
                new GraphQLProperty<Topic, bool>("Hidden", e => e.Hidden, e => e.Hidden, (e, v) => e.Hidden = v),
            ],
            [new GraphQLCollection<Topic, Article>("Articles", e => e.Articles, e => e.Articles)]),
    ];
}

/// <summary>
/// The descriptors for <see cref="ClashContext"/>: one table exposes the property <c>Ticket.ConcurrencyToken</c>, the
/// other leaves it out and exposes the navigation <c>Lane.ConcurrencyToken</c>.
/// </summary>
internal static class ClashGraphQL
{
    public static IReadOnlyList<GraphQLEntitySet> PropertySets { get; } =
    [
        new GraphQLEntitySet<Ticket>(
            "Tickets",
            () => new Ticket(),
            () => new Ticket(),
            [
                new GraphQLProperty<Ticket, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new GraphQLProperty<Ticket, string>("ConcurrencyToken", e => e.ConcurrencyToken, e => e.ConcurrencyToken, (e, v) => e.ConcurrencyToken = v),
                new GraphQLProperty<Ticket, int>("Revision", e => e.Revision, e => e.Revision, (e, v) => e.Revision = v),
            ],
            []),
    ];

    public static IReadOnlyList<GraphQLEntitySet> NavigationSets { get; } =
    [
        new GraphQLEntitySet<Ticket>(
            "Tickets",
            () => new Ticket(),
            () => new Ticket(),
            [
                new GraphQLProperty<Ticket, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new GraphQLProperty<Ticket, int>("Revision", e => e.Revision, e => e.Revision, (e, v) => e.Revision = v),
            ],
            []),
        new GraphQLEntitySet<Lane>(
            "Lanes",
            () => new Lane(),
            () => new Lane(),
            [
                new GraphQLProperty<Lane, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new GraphQLProperty<Lane, int>("Revision", e => e.Revision, e => e.Revision, (e, v) => e.Revision = v),
                new GraphQLProperty<Lane, int?>("ConcurrencyTokenId", e => e.ConcurrencyTokenId, e => e.ConcurrencyTokenId, (e, v) => e.ConcurrencyTokenId = v),
            ],
            [new GraphQLReference<Lane, Ticket>("ConcurrencyToken", e => e.ConcurrencyToken, e => e.ConcurrencyToken)]),
    ];
}
