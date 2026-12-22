using LittleMonkeyGene.OData.Tests.Models;
using LittleMonkeyGene.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.OData.UriParser;

namespace LittleMonkeyGene.OData.Tests.Query;

/// <summary>
/// How <see cref="FilterDepth"/> counts the nesting of a bound filter, at the top level and in <c>$expand</c> alike.
/// </summary>
public sealed class FilterDepthTests
{
    private static readonly ODataSchema Schema = EdmModelFactory.Build(
        ModelOf.Build<ShopContext>(), ShopOData.Sets, NullLogger.Instance, "LittleMonkeyGene.OData.Tests.Models");

    [Theory]
    [InlineData("Id add 1 sub 1 add 1 sub 1 add 1 sub 1 add 1 sub 1 gt 0")]
    [InlineData("Id mul 2 div 2 mod 3 mul 2 div 2 mod 3 gt 0")]
    [InlineData("Id gt 0 and Id lt 9 and Id ne 4 and Id ne 5")]
    public void Operators_of_one_precedence_form_one_chain(string filter)
        => FilterDepth.Of(Parse(filter).Expression).Should().BeLessThanOrEqualTo(3);

    [Theory]
    [InlineData("Id gt 1", 0)]
    [InlineData("Id gt 1 and Id lt 5", 1)]
    [InlineData("Id gt 1 and (Id lt 5 or Id eq 3)", 2)]
    [InlineData("Id add 1 mul 2 gt 0", 2)]
    public void Different_precedence_levels_nest(string filter, int depth)
        => FilterDepth.Of(Parse(filter).Expression).Should().Be(depth);

    // ODataLib 9's UriQueryExpressionParser.ParseComparison chains eq, ne, gt, ge, lt and le in one loop, so a
    // relational operator followed by an equality operator is one chain there, as it is here.
    [Theory]
    [InlineData("Id gt 0 eq true", 0)]
    [InlineData("Id le 0 ne true eq false", 0)]
    [InlineData("Id gt 0 eq true and Id lt 9", 1)]
    public void Relational_and_equality_operators_form_one_chain(string filter, int depth)
        => FilterDepth.Of(Parse(filter).Expression).Should().Be(depth);

    [Theory]
    [InlineData(1)]
    [InlineData(40)]
    [InlineData(99)]
    public void Redundant_parentheses_are_not_levels(int parentheses)
        => FilterDepth.Of(Parse(new string('(', parentheses) + "Id eq 1" + new string(')', parentheses)).Expression).Should().Be(0);

    [Theory]
    [InlineData(1)]
    [InlineData(32)]
    [InlineData(33)]
    public void Each_not_is_a_level(int nots)
        => FilterDepth.Of(Parse(string.Concat(Enumerable.Repeat("not ", nots)) + "(Id eq 1)").Expression).Should().Be(nots);

    [Theory]
    [InlineData(1)]
    [InlineData(33)]
    public void Each_negation_is_a_level(int negations)
        => FilterDepth.Of(Parse(string.Concat(Enumerable.Repeat("-", negations)) + "Id eq 1").Expression).Should().Be(negations);

    private static FilterClause Parse(string filter)
    {
        var root = new Uri("http://host/");
        return new ODataUriParser(Schema.Model, root, new Uri(root, $"Products?$filter={Uri.EscapeDataString(filter)}")).ParseFilter();
    }
}
