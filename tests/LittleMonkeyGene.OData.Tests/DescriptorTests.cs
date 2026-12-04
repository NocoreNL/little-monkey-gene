using System.Linq.Expressions;
using LittleMonkeyGene.OData.Tests.Models;
using Microsoft.OData;

namespace LittleMonkeyGene.OData.Tests;

public sealed class DescriptorTests
{
    private static ODataEntitySet<Product> Products => (ODataEntitySet<Product>)ShopOData.Sets[1];

    [Fact]
    public void Set_exposes_name_type_and_factory()
    {
        Products.Name.Should().Be("Products");
        Products.ClrType.Should().Be<Product>();
        Products.Create().Should().BeOfType<Product>();
        Products.Properties.Select(p => p.Name).Should().Contain("Price");
        Products.Navigations.Should().ContainSingle().Which.Should().Match<ODataNavigation<Product>>(
            n => n.Name == "Category" && n.TargetType == typeof(Category) && !n.IsCollection);
    }

    [Fact]
    public void Collection_navigation_reports_its_target()
    {
        var products = ((ODataEntitySet<Category>)ShopOData.Sets[0]).Navigations.Single();

        products.IsCollection.Should().BeTrue();
        products.TargetType.Should().Be<Product>();
    }

    [Fact]
    public void Access_replaces_the_template_parameter()
    {
        var instance = Expression.Parameter(typeof(Product), "x");

        var access = Property("Price").Access(instance);

        access.Should().BeAssignableTo<MemberExpression>().Which.Expression.Should().BeSameAs(instance);
        access.Type.Should().Be<double>();
    }

    [Fact]
    public void Literal_is_a_member_read_on_a_closure_constant()
    {
        var literal = Property("Id").Literal(5L);

        var member = literal.Should().BeAssignableTo<MemberExpression>().Subject;
        member.Expression.Should().BeOfType<ConstantExpression>();
        member.Type.Should().Be<int>();
        Expression.Lambda<Func<int>>(literal).Compile()().Should().Be(5);
    }

    [Theory]
    [InlineData("Retired")]
    [InlineData(1L)]
    public void Literal_converts_to_the_enum(object value)
    {
        var literal = Property("Status").Literal(value);

        Expression.Lambda<Func<ProductStatus>>(literal).Compile()().Should().Be(ProductStatus.Retired);
    }

    [Fact]
    public void Literal_accepts_an_odata_enum_value()
    {
        var literal = Property("Status").Literal(new ODataEnumValue("Active"));

        Expression.Lambda<Func<ProductStatus>>(literal).Compile()().Should().Be(ProductStatus.Active);
    }

    [Fact]
    public void Literal_null_on_a_nullable_property()
    {
        var literal = Property("Stock").Literal(null);

        literal.Type.Should().Be<int?>();
        Expression.Lambda<Func<int?>>(literal).Compile()().Should().BeNull();
    }

    [Theory]
    [InlineData("Id", null)]
    [InlineData("Id", "five")]
    [InlineData("Id", 5_000_000_000L)]
    [InlineData("Id", 1.5)]
    [InlineData("Status", "Unknown")]
    [InlineData("Name", 3)]
    public void Bad_literal_names_the_property(string property, object? value)
    {
        var act = () => Property(property).Literal(value);

        act.Should().Throw<ODataTranslationException>().WithMessage($"*{property}*");
    }

    [Fact]
    public void Get_and_set_use_the_typed_delegates()
    {
        var product = new Product { Price = 2.5 };

        Property("Price").Get(product).Should().Be(2.5);
        Property("Price").Set(product, 4);
        product.Price.Should().Be(4);
        Property("Price").CanWrite.Should().BeTrue();
        Property("Price").ValueType.Should().Be<double>();
    }

    [Fact]
    public void Property_without_setter_cannot_be_written()
    {
        var property = new ODataProperty<Product, int>("Id", e => e.Id, e => e.Id, null);

        property.CanWrite.Should().BeFalse();
        var act = () => property.Set(new Product(), 1);
        act.Should().Throw<InvalidOperationException>().WithMessage("*Id*");
    }

    private static ODataProperty<Product> Property(string name) => Products.Properties.Single(p => p.Name == name);
}
