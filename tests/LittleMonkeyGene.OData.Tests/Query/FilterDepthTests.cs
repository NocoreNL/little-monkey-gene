using LittleMonkeyGene.OData.Tests.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.OData.UriParser;

namespace LittleMonkeyGene.OData.Tests.Query;

/// <summary>
/// How <see cref="FilterDepth"/> counts the nesting of a bound filter, compared with how the top-level parser counts it.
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

    private static FilterClause Parse(string filter)
    {
        var root = new Uri("http://host/");
        return new ODataUriParser(Schema.Model, root, new Uri(root, $"Products?$filter={Uri.EscapeDataString(filter)}")).ParseFilter();
    }
}
