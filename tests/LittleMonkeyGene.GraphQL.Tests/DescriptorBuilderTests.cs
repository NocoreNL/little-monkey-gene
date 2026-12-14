using LittleMonkeyGene.GraphQL.Tests.Models;

namespace LittleMonkeyGene.GraphQL.Tests;

/// <summary>
/// <see cref="GraphQLDescriptorBuilder"/> turns Core's neutral entries into the adapter's descriptors.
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
                new PropertyEntry<Product, decimal>("Price", e => e.Price, e => e.Price, (e, v) => e.Price = v),
            ],
            [
                new ReferenceEntry<Product, Category>("Category", e => e.Category, e => e.Category),
            ]),
    ];

    [Fact]
    public void Builds_one_set_per_entry_in_order_at_its_entity_type()
    {
        var sets = GraphQLDescriptorBuilder.Build(Entries);

        sets.Select(s => (s.Name, s.ClrType)).Should().Equal(("Categories", typeof(Category)), ("Products", typeof(Product)));
        sets[0].Should().BeOfType<GraphQLEntitySet<Category>>();
        sets[1].Should().BeOfType<GraphQLEntitySet<Product>>();
    }

    [Fact]
    public void Takes_both_the_constructor_expression_and_the_compiled_factory_or_neither()
    {
        var sets = GraphQLDescriptorBuilder.Build(Entries);

        sets[0].CreateExpression.Should().BeNull();
        sets[0].CanCreateInstance.Should().BeFalse();
        sets[1].CreateExpression!.Type.Should().Be<Product>();
        ((GraphQLEntitySet<Product>)sets[1]).CreateInstance!().Name.Should().Be("made");
    }

    [Fact]
    public void Expression_without_factory_is_compiled_for_inserts()
    {
        var sets = GraphQLDescriptorBuilder.Build(
        [
            new EntitySetEntry<Product>("Products", () => new Product(), null, [], []),
        ]);

        var products = (GraphQLEntitySet<Product>)sets[0];
        products.CanCreateInstance.Should().BeTrue();
        products.CreateInstance!().Should().BeOfType<Product>();
        products.CreateExpression!.Type.Should().Be<Product>();
    }

    [Fact]
    public void Properties_keep_value_type_and_writability()
    {
        var categories = (GraphQLEntitySet<Category>)GraphQLDescriptorBuilder.Build(Entries)[0];

        categories.Properties.Select(p => (p.Name, p.ValueType, p.CanWrite))
            .Should().Equal(("Id", typeof(int), true), ("Name", typeof(string), false));
        var category = new Category { Id = 4 };
        categories.FindProperty("Id")!.Get(category).Should().Be(4);
        categories.FindProperty("Id")!.Set(category, 5);
        category.Id.Should().Be(5);
    }

    [Fact]
    public void Navigations_keep_their_kind_target_and_getter()
    {
        var sets = GraphQLDescriptorBuilder.Build(Entries);
        var category = new Category { Id = 1 };
        var product = new Product { Category = category };
        category.Products.Add(product);

        var products = ((GraphQLEntitySet<Category>)sets[0]).FindNavigation("Products");
        products.Should().BeOfType<GraphQLCollection<Category, Product>>();
        products!.Get(category).Should().BeSameAs(category.Products);
        var reference = ((GraphQLEntitySet<Product>)sets[1]).FindNavigation("Category");
        reference.Should().BeOfType<GraphQLReference<Product, Category>>();
        reference!.Get(product).Should().BeSameAs(category);
    }
}
