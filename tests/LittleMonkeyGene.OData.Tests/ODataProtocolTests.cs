using System.Linq.Expressions;
using LittleMonkeyGene.OData.Tests.Models;
using Microsoft.OData;

namespace LittleMonkeyGene.OData.Tests;

/// <summary>
/// The OData adapter's protocol: how Core's descriptors, built with it, convert the values the OData library gives and
/// refuse those that do not fit.
/// </summary>
public sealed class ODataProtocolTests
{
    private static EntitySet<Product> Products => (EntitySet<Product>)ShopOData.Sets[1];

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

        act.Should().Throw<ODataRequestException>().WithMessage($"*{property}*");
    }

    [Fact]
    public void Integer_out_of_range_of_the_enum_underlying_type_is_refused()
    {
        var size = new EntityProperty<Gadget, Size>("Size", g => g.Size, g => g.Size, null, ODataProtocol.Instance);

        Expression.Lambda<Func<Size>>(size.Literal(1L)).Compile()().Should().Be(Size.Large);
        var act = () => size.Literal(257L);
        act.Should().Throw<ODataRequestException>().WithMessage("*Size*");
    }

    [Theory]
    [InlineData(3L, Finish.Matte | Finish.Gloss)]
    [InlineData(0L, Finish.None)]
    [InlineData("Matte, Textured", Finish.Matte | Finish.Textured)]
    [InlineData("Gloss", Finish.Gloss)]
    public void Flags_combination_of_defined_members_is_accepted(object value, Finish expected)
    {
        var finish = new EntityProperty<Gadget, Finish>("Finish", g => g.Finish, g => g.Finish, null, ODataProtocol.Instance);

        Expression.Lambda<Func<Finish>>(finish.Literal(value)).Compile()().Should().Be(expected);
    }

    [Theory]
    [InlineData(4L)]
    [InlineData(128L)]
    [InlineData(-1L)]
    [InlineData("Matte, Unknown")]
    [InlineData("3")]
    [InlineData(" Matte")]
    [InlineData("Matte,,Gloss")]
    public void Flags_value_with_undefined_bits_or_names_is_refused(object value)
    {
        var finish = new EntityProperty<Gadget, Finish>("Finish", g => g.Finish, g => g.Finish, null, ODataProtocol.Instance);

        var act = () => finish.Literal(value);

        act.Should().Throw<ODataRequestException>().WithMessage("*Finish*");
    }

    [Theory]
    [InlineData("Active,Retired")]
    [InlineData(" Retired")]
    [InlineData("Retired ")]
    [InlineData("1")]
    [InlineData("retired")]
    public void Enum_name_must_be_a_single_defined_name(string value)
    {
        var act = () => Property("Status").Literal(value);

        act.Should().Throw<ODataRequestException>().WithMessage("*Status*");
    }

    [Theory]
    [InlineData(2.9999999999999996)]
    [InlineData(2.0000000000000004)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Integer_refuses_a_double_that_is_not_exactly_whole(double value)
    {
        var count = new EntityProperty<Gadget, int>("Count", g => g.Count, g => g.Count, null, ODataProtocol.Instance);

        var act = () => count.Literal(value);

        act.Should().Throw<ODataRequestException>().WithMessage("*Count*");
    }

    [Fact]
    public void Integer_accepts_a_whole_double()
    {
        var count = new EntityProperty<Gadget, int>("Count", g => g.Count, g => g.Count, null, ODataProtocol.Instance);

        Expression.Lambda<Func<int>>(count.Literal(3.0)).Compile()().Should().Be(3);
    }

    [Fact]
    public void Finite_value_too_large_for_a_float_is_refused()
    {
        var weight = new EntityProperty<Gadget, float>("Weight", g => g.Weight, g => g.Weight, null, ODataProtocol.Instance);

        Expression.Lambda<Func<float>>(weight.Literal(2.5)).Compile()().Should().Be(2.5f);
        var act = () => weight.Literal(1e300);
        act.Should().Throw<ODataRequestException>().WithMessage("*Weight*");
    }

    [Fact]
    public void Message_names_the_underlying_type_of_a_nullable_property()
    {
        var act = () => Property("Stock").Literal("many");

        act.Should().Throw<ODataRequestException>().WithMessage("*Stock*Int32 (nullable)*");
    }

    [Fact]
    public void Reference_any_is_a_bad_request_naming_filter()
    {
        var category = Products.FindNavigation("Category")!;
        var source = category.Access(Expression.Parameter(typeof(Product), "p"));

        var act = () => category.Any(source, null);

        act.Should().Throw<ODataRequestException>()
            .WithMessage("$filter: the navigation 'Category' leads to a single entity, not a collection.");
    }

    private static EntityProperty<Product> Property(string name) => Products.FindProperty(name)!;
}
