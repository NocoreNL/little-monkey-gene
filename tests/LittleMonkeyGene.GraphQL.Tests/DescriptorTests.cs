using System.Linq.Expressions;
using LittleMonkeyGene.GraphQL.Tests.Models;

namespace LittleMonkeyGene.GraphQL.Tests;

public sealed class DescriptorTests
{
    private static readonly GraphQLProperty<Product, int?> Stock = (GraphQLProperty<Product, int?>)ShopGraphQL.Products.Properties.Single(p => p.Name == "Stock");
    private static readonly GraphQLProperty<Product, ProductStatus> Status = (GraphQLProperty<Product, ProductStatus>)ShopGraphQL.Products.Properties.Single(p => p.Name == "Status");

    [Fact]
    public void Templates_are_what_a_selection_accepts()
    {
        var name = ShopGraphQL.Products.Properties.Single(p => p.Name == "Name");

        var selection = new EntitySelection(ShopGraphQL.Products.CreateExpression!, [name.Template], []);

        selection.EntityType.Should().Be<Product>();
        ShopGraphQL.Products.CreateInstance!().Should().BeOfType<Product>();
    }

    [Fact]
    public void Create_must_call_the_parameterless_constructor()
    {
        var act = () => new GraphQLEntitySet<Note>("Notes", () => Make(), null, [], []);

        act.Should().Throw<ArgumentException>().WithMessage("*Note*");
    }

    [Fact]
    public void Two_descriptors_of_one_name_fail()
    {
        var id = new GraphQLProperty<Note, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v);

        var act = () => new GraphQLEntitySet<Note>("Notes", () => new Note(), () => new Note(), [id, id], []);

        act.Should().Throw<ArgumentException>().WithMessage("*'Id'*");
    }

    [Fact]
    public void Literal_converts_to_the_property_type_as_a_parameter()
    {
        var literal = Stock.Literal(5);

        literal.Type.Should().Be<int?>();
        literal.Should().BeAssignableTo<MemberExpression>("EF must see a closure read, not a constant");
        Expression.Lambda<Func<int?>>(literal).Compile()().Should().Be(5);
        Status.Literal("OUT_OF_STOCK").Type.Should().Be<ProductStatus>();
        Expression.Lambda<Func<ProductStatus>>(Status.Literal("OUT_OF_STOCK")).Compile()().Should().Be(ProductStatus.OutOfStock);
        Expression.Lambda<Func<int?>>(Stock.Literal(null)).Compile()().Should().BeNull();
    }

    [Theory]
    [InlineData("five")]
    [InlineData(5.5)]
    [InlineData(5_000_000_000L)]
    public void Literal_refuses_a_value_that_does_not_fit(object value)
    {
        var act = () => Stock.Literal(value);

        act.Should().Throw<GraphQLBadRequestException>().WithMessage("*Stock*");
    }

    [Fact]
    public void Literal_refuses_an_undefined_enum_name()
    {
        var act = () => Status.Literal("RETIRED");

        act.Should().Throw<GraphQLBadRequestException>().WithMessage("*RETIRED*Status*");
    }

    [Fact]
    public void Get_and_set_convert_values()
    {
        var product = new Product();

        Stock.Set(product, 7L);
        Status.Set(product, "ACTIVE");

        Stock.Get(product).Should().Be(7);
        Status.Get(product).Should().Be(ProductStatus.Active);
        var version = ShopGraphQL.Products.Properties.Single(p => p.Name == "Version");
        version.CanWrite.Should().BeFalse();
        var act = () => version.Set(product, 1);
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Access_inlines_the_template()
    {
        var parameter = Expression.Parameter(typeof(Product), "p");

        Stock.Access(parameter).ToString().Should().Be("p.Stock");
        ShopGraphQL.Products.Navigations.Single(n => n.Name == "Category").Access(parameter).ToString().Should().Be("p.Category");
    }

    [Fact]
    public void Collections_test_any_and_all()
    {
        var parameter = Expression.Parameter(typeof(Category), "c");
        var products = ShopGraphQL.Categories.Navigations.Single();
        var source = products.Access(parameter);

        products.Any(source, null).ToString().Should().Be("c.Products.Any()");
        products.Any(source, p => Expression.Constant(true)).ToString().Should().Be("c.Products.Any(element => True)");
        products.All(source, p => Expression.Constant(true)).ToString().Should().Be("c.Products.All(element => True)");
        var reference = ShopGraphQL.Products.Navigations.Single(n => n.Name == "Category");
        var act = () => reference.Any(source, null);
        act.Should().Throw<GraphQLBadRequestException>();
    }

    private static Note Make() => new();
}
