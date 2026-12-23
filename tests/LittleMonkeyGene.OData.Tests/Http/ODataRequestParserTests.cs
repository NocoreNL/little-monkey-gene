using LittleMonkeyGene.OData.Tests.Models;
using LittleMonkeyGene.OData.Tests.OpenApi;
using LittleMonkeyGene.Testing;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.OData.UriParser;

namespace LittleMonkeyGene.OData.Tests.Http;

/// <summary>
/// What <see cref="ODataRequestParser"/> makes of a request without HTTP: the shape of its path and the facts the
/// handlers need, or the refusal of its path or of its parsed options.
/// </summary>
public sealed class ODataRequestParserTests
{
    private static readonly Uri Root = new("http://localhost/odata/");

    // Categories and Products, a function bound to a product and an imported action.
    private static readonly ODataSchema Schema = Build(api => api
        .BoundFunction<Similar, Product, NoArgs, IQueryable<Product>>("Similar")
        .Action<Touch, NoArgs, NoResult>("Touch"));

    // Products only as the target of Categories' navigation.
    private static readonly ODataSchema NestedOnly = Build(api => api
        .Configure(static r => new ApiConfiguration<ShopContext>(r).NestedOnly(db => db.Products)));

    [Fact]
    public void A_set_is_an_entity_set()
    {
        var parsed = Parse("GET", "Categories");

        parsed.Shape.Should().Be(RequestShape.EntitySet);
        parsed.Single.Should().BeFalse();
        parsed.CountOnly.Should().BeFalse();
        parsed.Navigations.Should().Be(0);
        parsed.Operation.Should().BeNull();
        parsed.OperationSegment.Should().BeNull();
        parsed.RootSet!.Identifier.Should().Be("Categories");
        parsed.RootKey.Should().BeNull();
    }

    [Fact]
    public void An_entity_by_key_is_an_entity()
    {
        var parsed = Parse("GET", "Categories(1)");

        parsed.Shape.Should().Be(RequestShape.Entity);
        parsed.Single.Should().BeTrue();
        parsed.CountOnly.Should().BeFalse();
        parsed.Navigations.Should().Be(0);
        parsed.Operation.Should().BeNull();
        parsed.RootSet!.Identifier.Should().Be("Categories");
        parsed.RootKey!.Keys.Should().ContainSingle().Which.Value.Should().Be(1);
    }

    [Fact]
    public void A_navigation_is_other()
    {
        var parsed = Parse("GET", "Categories(1)/Products");

        parsed.Shape.Should().Be(RequestShape.Other);
        parsed.Single.Should().BeFalse();
        parsed.CountOnly.Should().BeFalse();
        parsed.Navigations.Should().Be(1);
        parsed.Operation.Should().BeNull();
        parsed.RootSet.Should().BeNull();
        parsed.RootKey.Should().BeNull();
    }

    [Fact]
    public void A_key_after_a_navigation_is_other_and_single()
    {
        var parsed = Parse("GET", "Categories(1)/Products(2)");

        parsed.Shape.Should().Be(RequestShape.Other);
        parsed.Single.Should().BeTrue();
        parsed.CountOnly.Should().BeFalse();
        parsed.Navigations.Should().Be(1);
        parsed.Operation.Should().BeNull();
        parsed.RootSet.Should().BeNull();
        parsed.RootKey.Should().BeNull();
    }

    [Fact]
    public void A_count_is_other_and_count_only()
    {
        var parsed = Parse("GET", "Products/$count");

        parsed.Shape.Should().Be(RequestShape.Other);
        parsed.Single.Should().BeFalse();
        parsed.CountOnly.Should().BeTrue();
        parsed.Navigations.Should().Be(0);
        parsed.Operation.Should().BeNull();
        parsed.RootSet.Should().BeNull();
        parsed.RootKey.Should().BeNull();
    }

    [Fact]
    public void A_bound_function_is_other_with_its_operation()
    {
        var parsed = Parse("GET", "Products(1)/Similar()");

        parsed.Shape.Should().Be(RequestShape.Other);
        parsed.Single.Should().BeFalse();
        parsed.CountOnly.Should().BeFalse();
        parsed.Navigations.Should().Be(0);
        parsed.Operation!.Entry.Name.Should().Be("Similar");
        parsed.OperationSegment.Should().BeOfType<OperationSegment>();
        parsed.RootSet.Should().BeNull();
        parsed.RootKey.Should().BeNull();
    }

    [Fact]
    public void A_count_after_a_composable_function_keeps_the_operation()
    {
        var parsed = Parse("GET", "Products(1)/Similar()/$count");

        parsed.CountOnly.Should().BeTrue();
        parsed.Operation!.Entry.Name.Should().Be("Similar");
        parsed.OperationSegment.Should().BeSameAs(parsed.Path.ElementAt(2));
    }

    [Fact]
    public void An_imported_action_is_other_with_its_operation()
    {
        var parsed = Parse("POST", "Touch");

        parsed.Shape.Should().Be(RequestShape.Other);
        parsed.Single.Should().BeFalse();
        parsed.CountOnly.Should().BeFalse();
        parsed.Navigations.Should().Be(0);
        parsed.Operation!.Entry.Name.Should().Be("Touch");
        parsed.OperationSegment.Should().BeOfType<OperationImportSegment>();
        parsed.RootSet.Should().BeNull();
        parsed.RootKey.Should().BeNull();
    }

    [Fact]
    public void Metadata_is_metadata_and_its_options_are_not_parsed()
    {
        var parsed = Parse("GET", "$metadata?$filter=bad bad");

        parsed.Shape.Should().Be(RequestShape.Metadata);
        parsed.Single.Should().BeFalse();
        parsed.CountOnly.Should().BeFalse();
        parsed.Navigations.Should().Be(0);
        parsed.Operation.Should().BeNull();
        parsed.RootSet.Should().BeNull();
        parsed.RootKey.Should().BeNull();
    }

    [Fact]
    public void An_unknown_segment_is_unrecognized()
    {
        var act = () => Parse("GET", "Nope");

        act.Should().Throw<ODataUnrecognizedPathException>().WithMessage("Resource not found for the segment 'Nope'.");
    }

    [Fact]
    public void A_segment_after_an_operation_is_404()
    {
        var act = () => Parse("GET", "Products(1)/Similar()/Name");

        act.Should().Throw<ODataRequestException>()
            .Where(e => e.StatusCode == StatusCodes.Status404NotFound && e.Code == "NotFound")
            .WithMessage("Nothing can follow the operation Similar in the path.");
    }

    [Theory]
    [InlineData("GET", "Products")]
    [InlineData("PATCH", "products(1)")]
    public void A_nested_only_root_is_unrecognized_as_typed(string method, string relative)
    {
        var act = () => Parse(method, relative, NestedOnly);

        act.Should().Throw<ODataUnrecognizedPathException>()
            .WithMessage($"Resource not found for the segment '{relative.Split('(')[0]}'.");
    }

    [Fact]
    public void A_write_through_a_navigation_is_400()
    {
        var act = () => Parse("PATCH", "Categories(1)/Products(2)");

        act.Should().Throw<ODataRequestException>()
            .Where(e => e.StatusCode == StatusCodes.Status400BadRequest && e.Code == "BadRequest")
            .WithMessage("Writes through a navigation are not supported; address the entity through its own entity set.");
    }

    // ODataLib refuses a segment after $count itself, as an unrecognized path, before the parser's own segment check.
    [Fact]
    public void A_count_in_the_middle_of_the_path_is_unrecognized()
    {
        var act = () => Parse("GET", "Categories/$count/$metadata");

        act.Should().Throw<ODataUnrecognizedPathException>()
            .WithMessage("The request URI is not valid. The segment '$count' must be the last segment in the URI because it is one of the following: $ref, $batch, $count, $value, $metadata, a named media resource, an action, a noncomposable function, an action import, a noncomposable function import, an operation with void return type, or an operation import with void return type.");
    }

    [Fact]
    public void A_malformed_option_is_400_with_the_parser_message()
    {
        var act = () => Parse("GET", "Products(1)?$top=x");

        act.Should().Throw<ODataRequestException>()
            .Where(e => e.StatusCode == StatusCodes.Status400BadRequest)
            .WithMessage("Invalid value 'x' for $top query option found. The $top query option requires a non-negative integer value.");
    }

    // The limit is dispatch's, after the method is answered, so that a 405 still beats it.
    [Fact]
    public void A_path_over_the_navigation_limit_is_counted_not_refused()
    {
        var parsed = Parse("POST", "Categories(1)/Products(2)", options: new ODataOptions { MaxPathNavigations = 0 }, parseOptions: false);

        parsed.Navigations.Should().Be(1);
    }

    [Fact]
    public void A_deep_filter_is_refused_before_the_other_options_are_parsed()
    {
        var deep = string.Concat(Enumerable.Repeat("not ", 33)) + "(Id eq 1)";

        var act = () => Parse("GET", "Products?$filter=" + Uri.EscapeDataString(deep) + "&$top=x");

        act.Should().Throw<ODataRequestException>()
            .Where(e => e.StatusCode == StatusCodes.Status400BadRequest)
            .WithMessage("The $filter is nested deeper than 32 levels.");
    }

    [Fact]
    public void A_deep_filter_that_does_not_bind_is_refused_with_the_bind_message()
    {
        var deep = string.Concat(Enumerable.Repeat("not ", 33)) + "(Nope eq 1)";

        var act = () => Parse("GET", "Products?$filter=" + Uri.EscapeDataString(deep));

        act.Should().Throw<ODataRequestException>()
            .Where(e => e.StatusCode == StatusCodes.Status400BadRequest)
            .Which.Message.Should().Contain("Nope").And.NotContain("nested deeper");
    }

    [Fact]
    public void Redundant_parentheses_are_not_levels()
    {
        var parenthesized = new string('(', 40) + "Id eq 1" + new string(')', 40);

        var parsed = Parse("GET", "Products?$filter=" + Uri.EscapeDataString(parenthesized));

        parsed.Parser.ParseFilter().Should().NotBeNull();
    }

    // The path is parsed and checked first, then, unless it ends in $metadata, its options, as dispatch does once the
    // method and the query-option rules have been answered.
    private static ParsedRequest Parse(string method, string relative, ODataSchema? schema = null, ODataOptions? options = null, bool parseOptions = true)
    {
        var url = new Uri(Root, relative);
        var parser = new ODataRequestParser(schema ?? Schema, options ?? new ODataOptions());
        var parsed = parser.ParsePath(method, Root, url.AbsoluteUri);
        if (parseOptions && parsed.Shape is not RequestShape.Metadata)
        {
            parser.ParseOptions(parsed);
        }

        return parsed;
    }

    private static ODataSchema Build(Func<ApiModelBuilder, ApiModelBuilder> configure)
    {
        var api = configure(new ApiModelBuilder().Entity<Category>("Categories", _ => { }).Entity<Product>("Products", _ => { })).Build();
        return EdmModelFactory.Build(
            ModelOf.Build<ShopContext>(),
            ShopOData.Sets,
            NullLogger.Instance,
            "LittleMonkeyGene.OData.Tests.Models",
            operations: api.Operations,
            entries:
            [
                new OperationEntry<NoArgs>("Similar", typeof(Similar), typeof(Product), [], [], false, _ => NoArgs.Value),
                new OperationEntry<NoArgs>("Touch", typeof(Touch), null, [], [], false, _ => NoArgs.Value),
            ],
            configured: api);
    }
}
