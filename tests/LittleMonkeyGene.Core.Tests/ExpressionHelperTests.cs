using System.Linq.Expressions;

namespace LittleMonkeyGene.Core.Tests;

public class ExpressionHelperTests
{
    private enum ProductStatus
    {
        Active,
        Retired,
    }

    [Fact]
    public void TypeNames_names_nullable_and_generic_types()
    {
        TypeNames.Of(typeof(int?)).Should().Be("Int32 (nullable)");
        TypeNames.Of(typeof(HashSet<string>)).Should().Be("HashSet<String>");
    }

    [Fact]
    public void Excerpt_quotes_short_values_whole()
    {
        Excerpt.Of(42).Should().Be("42");
        Excerpt.Of(null).Should().BeEmpty();
        Excerpt.Of(new string('x', 40)).Should().Be(new string('x', 40));
        Excerpt.Of(new string('x', 41)).Should().Be(new string('x', 40) + "...");
    }

    [Fact]
    public void ValueComparison_orders_strings_through_Compare()
    {
        var a = Expression.Parameter(typeof(string), "a");
        var b = Expression.Parameter(typeof(string), "b");

        var comparison = ValueComparison.Make(ExpressionType.GreaterThan, a, b).Should().BeAssignableTo<BinaryExpression>().Subject;

        comparison.NodeType.Should().Be(ExpressionType.GreaterThan);
        comparison.Left.Should().BeAssignableTo<MethodCallExpression>().Which.Method.Should().BeSameAs(StringMethods.Compare);
    }

    [Fact]
    public void ValueComparison_orders_nullable_enums_through_their_underlying_type()
    {
        var a = Expression.Parameter(typeof(ProductStatus?), "a");
        var b = Expression.Parameter(typeof(ProductStatus?), "b");

        var comparison = ValueComparison.Make(ExpressionType.LessThan, a, b).Should().BeAssignableTo<BinaryExpression>().Subject;

        comparison.Left.Should().BeAssignableTo<UnaryExpression>().Which.Type.Should().Be<int?>();
        comparison.Right.Should().BeAssignableTo<UnaryExpression>().Which.Type.Should().Be<int?>();
    }
}
