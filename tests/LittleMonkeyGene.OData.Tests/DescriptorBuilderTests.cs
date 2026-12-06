using LittleMonkeyGene.OData.Tests.Models;

namespace LittleMonkeyGene.OData.Tests;

/// <summary>
/// <see cref="ODataDescriptorBuilder"/> turns Core's neutral entries into the adapter's descriptors.
/// </summary>
public sealed class DescriptorBuilderTests
{
    private static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        new EntitySetEntry<Category>(
            "Categories",
            null,
            null,
            [
                new PropertyEntry<Category, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Category, string>("Name", e => e.Name, e => e.Name, null),
            ],
            [
                new CollectionEntry<Category, Product>("Products", e => e.Products, e => e.Products),
            ]),
        new EntitySetEntry<Product>(
            "Products",
            () => new Product(),
            () => new Product { Name = "made" },
            [
                new PropertyEntry<Product, double>("Price", e => e.Price, e => e.Price, (e, v) => e.Price = v),
            ],
            [
                new ReferenceEntry<Product, Category>("Category", e => e.Category, e => e.Category),
            ]),
    ];

    [Fact]
    public void Builds_one_set_per_entry_in_order_at_its_entity_type()
    {
        var sets = ODataDescriptorBuilder.Build(Entries);

        sets.Select(s => (s.Name, s.ClrType)).Should().Equal(("Categories", typeof(Category)), ("Products", typeof(Product)));
        sets[0].Should().BeOfType<ODataEntitySet<Category>>();
        sets[1].Should().BeOfType<ODataEntitySet<Product>>();
    }

    [Fact]
    public void Takes_the_factory_for_inserts_and_the_expression_for_projections()
    {
        var sets = ODataDescriptorBuilder.Build(Entries);

        var categories = (ODataEntitySet<Category>)sets[0];
        categories.Create.Should().BeNull();
        categories.CreateExpression.Should().BeNull();
        var products = (ODataEntitySet<Product>)sets[1];
        products.CreateExpression!.Type.Should().Be<Product>();
        products.Create!().Name.Should().Be("made", "inserts use the precompiled factory, not the expression compiled");
    }

    [Fact]
    public void Factory_without_expression_inserts_but_does_not_project()
    {
        var sets = ODataDescriptorBuilder.Build(
        [
            new EntitySetEntry<Product>("Products", null, () => new Product { Name = "made" }, [], []),
        ]);

        var products = (ODataEntitySet<Product>)sets[0];
        products.Create!().Name.Should().Be("made");
        products.CreateExpression.Should().BeNull();
    }

    [Fact]
    public void Expression_without_factory_is_compiled_for_inserts()
    {
        var sets = ODataDescriptorBuilder.Build(
        [
            new EntitySetEntry<Product>("Products", () => new Product(), null, [], []),
        ]);

        var products = (ODataEntitySet<Product>)sets[0];
        products.Create!().Should().BeOfType<Product>();
        products.CreateExpression!.Type.Should().Be<Product>();
    }

    [Fact]
    public void Properties_keep_value_type_and_writability()
    {
        var categories = (ODataEntitySet<Category>)ODataDescriptorBuilder.Build(Entries)[0];

        categories.Properties.Select(p => (p.Name, p.ValueType, p.CanWrite))
            .Should().Equal(("Id", typeof(int), true), ("Name", typeof(string), false));
        var category = new Category { Id = 4 };
        categories.FindProperty("Id")!.Get(category).Should().Be(4);
        categories.FindProperty("Id")!.Set(category, 5);
        category.Id.Should().Be(5);
    }

    [Fact]
    public void Navigations_keep_their_kind_and_target()
    {
        var sets = ODataDescriptorBuilder.Build(Entries);

        ((ODataEntitySet<Category>)sets[0]).FindNavigation("Products")
            .Should().BeOfType<ODataCollection<Category, Product>>();
        ((ODataEntitySet<Product>)sets[1]).FindNavigation("Category")
            .Should().BeOfType<ODataReference<Product, Category>>()
            .Which.ReferencePath.Should().NotBeNull();
    }
}
