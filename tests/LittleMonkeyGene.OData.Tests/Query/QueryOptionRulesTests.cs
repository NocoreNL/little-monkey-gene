using LittleMonkeyGene.OData.Tests.Http;
using LittleMonkeyGene.OData.Tests.Models;
using LittleMonkeyGene.OData.Tests.OpenApi;
using LittleMonkeyGene.Testing;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging.Abstractions;

namespace LittleMonkeyGene.OData.Tests.Query;

/// <summary>
/// What <see cref="QueryOptionRules"/> refuses, without HTTP: one row per rule, path shape and tier, each with its exact
/// message, and the requests whose options are taken.
/// </summary>
public sealed class QueryOptionRulesTests
{
    private const string ExpandStar = "$expand: '$expand=*' is not supported; name each navigation to expand.";

    private const string Levels = "$expand: $levels is not supported; name each navigation to expand.";

    private static readonly Uri Root = new("http://localhost/odata/");

    // Categories and Products, a composable function bound to a product, a function with a value result, a function with
    // a list of entities as its result and an imported action.
    private static readonly ODataSchema Schema = Build();

    [Theory]
    [InlineData("Products?$search=x", "The query option '$search' is not supported.")]
    [InlineData("Products?$format=json", "The query option '$format' is not supported.")]
    [InlineData("Products?$Search=x&$filter=Id eq 1", "The query option '$Search' is not supported.")]
    [InlineData("Products(1)?$top=x", "The query option '$top' applies to collections only.")]
    [InlineData("Products(1)?$filter=Id eq 1", "The query option '$filter' applies to collections only.")]
    [InlineData("Products(1)?$COUNT=true", "The query option '$COUNT' applies to collections only.")]
    [InlineData("Categories(1)/Products(2)?$orderby=Name", "The query option '$orderby' applies to collections only.")]
    [InlineData("Products/$count?$orderby=Nope", "The query option '$orderby' does not apply to $count.")]
    [InlineData("Products/$count?$expand=Category", "The query option '$expand' does not apply to $count.")]
    [InlineData("Products(1)?$search=x&$top=1", "The query option '$search' is not supported.")]
    [InlineData("Products(1)?$top=1&$search=x", "The query option '$top' applies to collections only.")]
    public void A_read_refuses_what_its_path_does_not_take(string relative, string message)
        => Refused("GET", relative).Should().Be(message);

    [Theory]
    [InlineData("Products?$filter=Id eq&$orderby=Nope&$top=x&$skip=1&$count=true&$select=Name&$expand=Category")]
    [InlineData("Products(1)?$select=Name&$expand=Category")]
    [InlineData("Products/$count?$filter=Id eq 1")]
    [InlineData("Products?custom=1&topper=1&levels=2")]
    [InlineData("Products?$top=1&@p=1")]
    public void A_read_takes_the_options_of_its_path(string relative)
        => Refused("GET", relative).Should().BeNull();

    [Theory]
    [InlineData("POST", "Products?$select=Name", "The query option '$select' is not supported on POST.")]
    [InlineData("POST", "Products?$expand=Category($levels=2)", "The query option '$expand' is not supported on POST.")]
    [InlineData("POST", "Products?$expand=*", "The query option '$expand' is not supported on POST.")]
    [InlineData("PATCH", "Products(1)?$filter=Id eq", "The query option '$filter' is not supported on PATCH.")]
    [InlineData("Patch", "Products(1)?$top=1", "The query option '$top' is not supported on Patch.")]
    [InlineData("PUT", "Products(1)?$format=json", "The query option '$format' is not supported on PUT.")]
    [InlineData("DELETE", "Products(1)?$select=Name", "The query option '$select' is not supported on DELETE.")]
    [InlineData("POST", "Touch?$select=Name", "The query option '$select' is not supported on POST.")]
    public void A_write_or_an_action_refuses_every_system_option(string method, string relative, string message)
        => Refused(method, relative).Should().Be(message);

    [Theory]
    [InlineData("POST", "Products?custom=1")]
    [InlineData("DELETE", "Products(1)")]
    [InlineData("POST", "Touch?custom=1")]
    public void A_write_or_an_action_takes_other_options(string method, string relative)
        => Refused(method, relative).Should().BeNull();

    [Theory]
    [InlineData("Total()?$filter=true", "$filter cannot be applied to the result of Total.")]
    [InlineData("Total()?$select=Name", "$select cannot be applied to the result of Total.")]
    [InlineData("Total()?$COUNT=true", "$COUNT cannot be applied to the result of Total.")]
    [InlineData("Shelves()?$top=1", "$top cannot be applied to the result of Shelves.")]
    [InlineData("Products(1)/Similar()?$search=x", "The query option '$search' is not supported.")]
    [InlineData("Products(1)/Similar()/$count?$top=1", "The query option '$top' does not apply to $count.")]
    public void A_function_result_refuses_what_it_does_not_take(string relative, string message)
        => Refused("GET", relative).Should().Be(message);

    [Theory]
    [InlineData("Total()?$format=json&custom=1")]
    [InlineData("Shelves()?$select=Name&$expand=Products&$format=json")]
    [InlineData("Products(1)/Similar()?$filter=Id eq 1&$top=1&$format=json")]
    public void A_function_result_takes_its_options(string relative)
        => Refused("GET", relative).Should().BeNull();

    [Theory]
    [InlineData("Products?$expand=*", ExpandStar)]
    [InlineData("Products?$EXPAND=Category($levels=2)", Levels)]
    [InlineData("Products(1)?$top=1&$expand=*", ExpandStar)]
    [InlineData("Products/$count?$top=1&$expand=*", ExpandStar)]
    [InlineData("Shelves()?$expand=*", ExpandStar)]
    [InlineData("Products(1)/Similar()?$expand=*", ExpandStar)]
    public void The_expand_forms_beat_the_options_of_the_path(string relative, string message)
        => Refused("GET", relative).Should().Be(message);

    [Theory]
    [InlineData("Total()?$expand=*", "$expand cannot be applied to the result of Total.")]
    [InlineData("Total()?$top=1&$expand=*", "$top cannot be applied to the result of Total.")]
    [InlineData("Products(1)/Similar()?$search=x&$expand=*", "The query option '$search' is not supported.")]
    public void The_function_result_rule_beats_the_expand_forms(string relative, string message)
        => Refused("GET", relative).Should().Be(message);

    [Theory]
    [InlineData("GET", "Products?top=1", "The query option 'top' needs a '$': system query options are written '$top'.")]
    [InlineData("GET", "Products(1)?TOP=1", "The query option 'TOP' needs a '$': system query options are written '$top'.")]
    [InlineData("GET", "Products/$count?Filter=Id eq 1", "The query option 'Filter' needs a '$': system query options are written '$filter'.")]
    [InlineData("GET", "Products(1)?select=Name&$search=x", "The query option 'select' needs a '$': system query options are written '$select'.")]
    [InlineData("GET", "Products(1)?$search=x&select=Name", "The query option 'select' needs a '$': system query options are written '$select'.")]
    [InlineData("PATCH", "Products(1)?select=Name", "The query option 'select' needs a '$': system query options are written '$select'.")]
    [InlineData("DELETE", "Products(1)?expand=Category", "The query option 'expand' needs a '$': system query options are written '$expand'.")]
    [InlineData("POST", "Touch?filter=1", "The query option 'filter' needs a '$': system query options are written '$filter'.")]
    [InlineData("GET", "Total()?filter=true", "The query option 'filter' needs a '$': system query options are written '$filter'.")]
    [InlineData("GET", "Products(1)/Similar()?top=1", "The query option 'top' needs a '$': system query options are written '$top'.")]
    [InlineData("GET", "Shelves()?top=1", "The query option 'top' needs a '$': system query options are written '$top'.")]
    [InlineData("POST", "Products?$select=Name&select=Name", "The query option 'select' needs a '$': system query options are written '$select'.")]
    [InlineData("GET", "Products?skiptoken=a", "The query option 'skiptoken' needs a '$': system query options are written '$skiptoken'.")]
    [InlineData("GET", "Products?deltatoken=a", "The query option 'deltatoken' needs a '$': system query options are written '$deltatoken'.")]
    [InlineData("GET", "Products?id=1", "The query option 'id' needs a '$': system query options are written '$id'.")]
    [InlineData("GET", "Products?index=1", "The query option 'index' needs a '$': system query options are written '$index'.")]
    [InlineData("GET", "Products?compute=a", "The query option 'compute' needs a '$': system query options are written '$compute'.")]
    [InlineData("GET", "Products?apply=a", "The query option 'apply' needs a '$': system query options are written '$apply'.")]
    [InlineData("GET", "Products?format=a", "The query option 'format' needs a '$': system query options are written '$format'.")]
    [InlineData("GET", "Products?search=a", "The query option 'search' needs a '$': system query options are written '$search'.")]
    [InlineData("GET", "Products?orderby=a", "The query option 'orderby' needs a '$': system query options are written '$orderby'.")]
    [InlineData("GET", "Products?skip=1", "The query option 'skip' needs a '$': system query options are written '$skip'.")]
    [InlineData("GET", "Products?count=1", "The query option 'count' needs a '$': system query options are written '$count'.")]
    public void A_system_option_without_its_dollar_is_refused(string method, string relative, string message)
        => Refused(method, relative).Should().Be(message);

    private static string? Refused(string method, string relative)
    {
        var url = new Uri(Root, relative);
        var query = new QueryCollection(QueryHelpers.ParseQuery(url.Query));
        var parsed = new ODataRequestParser(Schema, new ODataOptions()).ParsePath(method, Root, url.AbsoluteUri);
        try
        {
            QueryOptionRules.Check(parsed, method, query);
            return null;
        }
        catch (ODataRequestException e)
        {
            e.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
            e.Code.Should().Be("BadRequest");
            return e.Message;
        }
    }

    private static ODataSchema Build()
    {
        var api = new ApiModelBuilder()
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", _ => { })
            .BoundFunction<Similar, Product, NoArgs, IQueryable<Product>>("Similar")
            .Function<Total, NoArgs, int>("Total")
            .Function<Shelves, NoArgs, IReadOnlyList<Category>>("Shelves")
            .Action<Touch, NoArgs, NoResult>("Touch")
            .Build();
        return EdmModelFactory.Build(
            ModelOf.Build<ShopContext>(),
            ShopOData.Sets,
            NullLogger.Instance,
            "LittleMonkeyGene.OData.Tests.Models",
            operations: api.Operations,
            entries:
            [
                new OperationEntry<NoArgs>("Similar", typeof(Similar), typeof(Product), [], [], false, _ => NoArgs.Value),
                new OperationEntry<NoArgs>("Total", typeof(Total), null, [], [], false, _ => NoArgs.Value),
                new OperationEntry<NoArgs>("Shelves", typeof(Shelves), null, [], [], false, _ => NoArgs.Value),
                new OperationEntry<NoArgs>("Touch", typeof(Touch), null, [], [], false, _ => NoArgs.Value),
            ],
            configured: api);
    }
}
