using System.Linq.Expressions;
using LittleMonkeyGene.GraphQL.Tests.Models;

namespace LittleMonkeyGene.GraphQL.Tests;

/// <summary>
/// The GraphQL adapter's protocol: how Core's descriptors, built with it, convert the values Hot Chocolate gives and
/// refuse those that do not fit.
/// </summary>
public sealed class GraphQLProtocolTests
{
    private static readonly EntityProperty<Product> Stock = ShopGraphQL.Products.FindProperty("Stock")!;
    private static readonly EntityProperty<Product> Status = ShopGraphQL.Products.FindProperty("Status")!;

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
        var version = ShopGraphQL.Products.FindProperty("Version")!;
        version.CanWrite.Should().BeFalse();
        var act = () => version.Set(product, 1);
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Reference_any_is_a_bad_request_naming_the_navigation()
    {
        var category = ShopGraphQL.Products.FindNavigation("Category")!;
        var source = category.Access(Expression.Parameter(typeof(Product), "p"));

        var act = () => category.Any(source, null);

        act.Should().Throw<GraphQLBadRequestException>()
            .WithMessage("The navigation 'Category' leads to a single entity, not a collection.");
    }
}
