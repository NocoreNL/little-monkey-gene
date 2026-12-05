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

    [Fact]
    public void NumberConversion_refuses_fractions_for_integers()
    {
        NumberConversion.TryConvert(1.5, typeof(int), out _).Should().BeFalse();

        NumberConversion.TryConvert(2.0, typeof(int), out var result).Should().BeTrue();
        result.Should().Be(2);
    }

    [Fact]
    public void NumberConversion_refuses_out_of_range()
        => NumberConversion.TryConvert(300L, typeof(byte), out _).Should().BeFalse();

    [Fact]
    public void NumberConversion_refuses_infinity_for_decimal()
        => NumberConversion.TryConvert(double.PositiveInfinity, typeof(decimal), out _).Should().BeFalse();

    [Fact]
    public void CollectionQuantifier_builds_a_fresh_parameter_per_call()
    {
        var source = Expression.Parameter(typeof(IEnumerable<string>), "source");
        var parameters = new List<ParameterExpression>();
        Expression Body(ParameterExpression element)
        {
            parameters.Add(element);
            return Expression.Constant(true);
        }

        var first = CollectionQuantifier<string>.Any(source, Body).Should().BeAssignableTo<MethodCallExpression>().Subject;
        var second = CollectionQuantifier<string>.Any(source, Body).Should().BeAssignableTo<MethodCallExpression>().Subject;

        var firstLambda = first.Arguments[1].Should().BeAssignableTo<LambdaExpression>().Subject;
        var secondLambda = second.Arguments[1].Should().BeAssignableTo<LambdaExpression>().Subject;
        firstLambda.Parameters[0].Should().NotBeSameAs(secondLambda.Parameters[0]);
        parameters.Should().HaveCount(2);
    }
}
