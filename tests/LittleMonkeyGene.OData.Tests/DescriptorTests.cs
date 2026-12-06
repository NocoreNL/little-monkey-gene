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
        Products.Create!().Should().BeOfType<Product>();
        Products.Properties.Select(p => p.Name).Should().Contain("Price");
        Products.Navigations.Should().ContainSingle().Which.Should().Match<ODataNavigation<Product>>(
            n => n.Name == "Category" && n.TargetType == typeof(Category) && !n.IsCollection);
    }

    [Fact]
    public void Create_expression_is_kept_only_for_a_parameterless_constructor_call()
    {
        Products.CreateExpression!.Arguments.Should().BeEmpty();
        new ODataEntitySet<Product>("Products", () => new Product { Name = "x" }, [], []).CreateExpression.Should().BeNull();
        new ODataEntitySet<Product>("Products", null, [], []).Create.Should().BeNull();
    }

    [Fact]
    public void Property_can_project_only_a_settable_property_read_on_its_parameter()
    {
        var name = new ODataProperty<Product, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v);
        var length = new ODataProperty<Product, int>("Length", e => e.Name.Length, e => e.Name.Length, null);
        var revision = new ODataProperty<Models.Sales.Ticket, int>("Revision", e => e.Revision, e => e.Revision, null);

        name.CanProject.Should().BeTrue();
        name.Template.Should().BeAssignableTo<Expression<Func<Product, string>>>();
        name.GetBoxed(new Product { Name = "boxed" }).Should().Be("boxed");
        length.CanProject.Should().BeFalse();
        revision.CanProject.Should().BeFalse();
    }

    [Fact]
    public void Navigation_reads_its_value_through_its_template_when_given_no_getter()
    {
        var category = new Category { Name = "c" };
        var product = new Product { Category = category };

        Products.FindNavigation("Category")!.GetBoxed(product).Should().BeSameAs(category);
        ((ODataEntitySet<Category>)ShopOData.Sets[0]).FindNavigation("Products")!.GetBoxed(category).Should().BeAssignableTo<IEnumerable<Product>>();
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

        // The guard refuses a captured value whose type is built from an entity type, such as a closure of ODataProperty<Product, int>.
        member.Expression!.Type.GenericTypeArguments.Should().NotContain(typeof(Product));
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

        act.Should().Throw<ODataRequestException>().WithMessage($"*{property}*");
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

    [Fact]
    public void Integer_out_of_range_of_the_enum_underlying_type_is_refused()
    {
        var size = new ODataProperty<Gadget, Size>("Size", g => g.Size, g => g.Size, null);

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
        var finish = new ODataProperty<Gadget, Finish>("Finish", g => g.Finish, g => g.Finish, null);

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
        var finish = new ODataProperty<Gadget, Finish>("Finish", g => g.Finish, g => g.Finish, null);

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
        var count = new ODataProperty<Gadget, int>("Count", g => g.Count, g => g.Count, null);

        var act = () => count.Literal(value);

        act.Should().Throw<ODataRequestException>().WithMessage("*Count*");
    }

    [Fact]
    public void Integer_accepts_a_whole_double()
    {
        var count = new ODataProperty<Gadget, int>("Count", g => g.Count, g => g.Count, null);

        Expression.Lambda<Func<int>>(count.Literal(3.0)).Compile()().Should().Be(3);
    }

    [Fact]
    public void Finite_value_too_large_for_a_float_is_refused()
    {
        var weight = new ODataProperty<Gadget, float>("Weight", g => g.Weight, g => g.Weight, null);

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
    public void Order_refuses_a_path_that_does_not_lead_to_the_declaring_type()
    {
        var query = new ApiQuery<Category>(null!, null!);
        Expression<Func<Category, Category>> wrongTarget = c => c;

        var act = () => Property("Price").Order(query, wrongTarget, descending: false, then: false);

        act.Should().Throw<ArgumentException>().WithMessage("*Price*Category*Product*");
    }

    private static ODataProperty<Product> Property(string name) => Products.Properties.Single(p => p.Name == name);
}
