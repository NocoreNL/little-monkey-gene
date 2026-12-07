using System.Globalization;
using System.Net;
using System.Text.Json;
using LittleMonkeyGene.OData.Tests.Models;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.OData.Tests.Http;

public sealed record Span(double From, double? To);

public sealed record TallyArgs(ProductStatus Status, IReadOnlyList<int> Counts, Span Window, string? Note);

/// <summary>
/// An unbound function that echoes its arguments, to show how each kind of parameter arrives.
/// </summary>
public sealed class Tally : IFunction<TallyArgs, string>
{
    public string Invoke(TallyArgs args, FunctionContext context)
        => string.Create(
            CultureInfo.InvariantCulture,
            $"{args.Status}|{string.Join(",", args.Counts)}|{args.Window.From}-{args.Window.To?.ToString(CultureInfo.InvariantCulture) ?? "open"}|{args.Note ?? "none"}");
}

public sealed class FunctionTests
{
    private const string Namespace = "LittleMonkeyGene.Samples.Shop";

    // Tenant 1 sees the hammer (10) and the saw (20) of ShopSeed; the drill (30) is tenant 2's, and the rake (8) is
    // retired and hidden from everyone.
    private const int AtLeastTen = 2;
    private const int AtLeastFifteen = 1;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Unbound_function_returns_a_scalar()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync("/odata/PriceCount(minPrice=10)", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        json.RootElement.GetProperty("@odata.context").GetString().Should().EndWith("/odata/$metadata#Edm.Int32");
        json.RootElement.GetProperty("value").GetInt32().Should().Be(AtLeastTen);
    }

    [Fact]
    public async Task Qualified_name_resolves()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync($"/odata/{Namespace}.PriceCount(minPrice=10)", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        json.RootElement.GetProperty("value").GetInt32().Should().Be(AtLeastTen);
    }

    [Fact]
    public async Task Names_match_case_insensitively_when_nothing_matches_exactly()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync("/odata/pricecount(MinPrice=10)", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        json.RootElement.GetProperty("value").GetInt32().Should().Be(AtLeastTen);
    }

    [Fact]
    public async Task Alias_parameter()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync("/odata/PriceCount(minPrice=@p)?@p=15", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        json.RootElement.GetProperty("value").GetInt32().Should().Be(AtLeastFifteen);
    }

    [Fact]
    public async Task Undefined_alias_is_400()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync("/odata/PriceCount(minPrice=@p)", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var error = await ErrorOf(response);
        error.Code.Should().Be("BadRequest");
        error.Message.Should().Be("The parameter alias @p is not defined.");
    }

    [Theory]
    [InlineData("/odata/PriceCount()")]
    [InlineData("/odata/PriceCount")]
    public async Task Missing_parameter_is_400(string url)
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync(url, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var error = await ErrorOf(response);
        error.Code.Should().Be("BadRequest");
        error.Message.Should().Be("The parameter minPrice of PriceCount is required.");
    }

    [Theory]
    [InlineData("/odata/PriceCount(minPrice=null)")]
    [InlineData("/odata/PriceCount(minPrice=@p)?@p=null")]
    public async Task Null_for_a_required_parameter_is_400(string url)
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync(url, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Be("Cannot bind the literal 'null' to the non-nullable type 'Edm.Double'. Non-nullable types must have a value.");
    }

    [Fact]
    public async Task Enum_collection_and_record_parameters_arrive_converted()
    {
        await using var host = await TallyHostAsync();

        var inline = await host.Client.GetAsync(
            "/odata/Tally(status=LittleMonkeyGene.OData.Tests.Models.ProductStatus'Retired',counts=[1,2],window={\"From\":1.5,\"To\":4},note='hi')",
            Ct);
        var aliased = await host.Client.GetAsync(
            "/odata/Tally(status=@s,counts=@c,window=@w,note=null)?@s=LittleMonkeyGene.OData.Tests.Models.ProductStatus'Active'&@c=[]&@w={\"From\":2}",
            Ct);

        inline.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var json = await Json(inline))
        {
            json.RootElement.GetProperty("@odata.context").GetString().Should().EndWith("/odata/$metadata#Edm.String");
            json.RootElement.GetProperty("value").GetString().Should().Be("Retired|1,2|1.5-4|hi");
        }

        aliased.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var json = await Json(aliased))
        {
            json.RootElement.GetProperty("value").GetString().Should().Be("Active||2-open|none");
        }
    }

    [Theory]
    [InlineData("/odata/Tally(status=LittleMonkeyGene.OData.Tests.Models.ProductStatus'Active',counts=[1],window={\"To\":1},note=null)", "The parameter From of Tally is required.")]
    [InlineData("/odata/Tally(status=LittleMonkeyGene.OData.Tests.Models.ProductStatus'Active',counts=[1],window={\"From\":1,\"Wide\":true},note=null)", "The parameter window has no member Wide.")]
    [InlineData("/odata/Tally(status=LittleMonkeyGene.OData.Tests.Models.ProductStatus'Active',counts=[1.5],window={\"From\":1},note=null)", "Cannot bind the literal '1.5' to the expected type 'Edm.Int32'.")]
    public async Task Invalid_structured_parameters_are_400(string url, string message)
    {
        await using var host = await TallyHostAsync();

        var response = await host.Client.GetAsync(url, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Be(message);
    }

    [Fact]
    public async Task Invalid_parameter_value_is_400()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync("/odata/PriceCount(minPrice='ten')", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Be("Cannot bind the literal ''ten'' to the expected type 'Edm.Double'.");
    }

    [Fact]
    public async Task POST_to_a_function_is_405_with_Allow_GET()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().PostAsync("/odata/PriceCount(minPrice=10)", new StringContent("{}"), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
        response.Content.Headers.Allow.Should().Equal("GET");
        var error = await ErrorOf(response);
        error.Code.Should().Be("MethodNotAllowed");
        error.Message.Should().Be("The function PriceCount answers GET only.");
    }

    [Fact]
    public async Task Wrong_methods_on_operations_are_405()
    {
        await using var shop = await ShopFactory.StartAsync();
        var client = shop.Client();

        var patch = await client.PatchAsync("/odata/PriceCount(minPrice=10)", new StringContent("{}"), Ct);
        var get = await client.GetAsync("/odata/Products(1)/Discontinue", Ct);
        var delete = await client.DeleteAsync("/odata/Products(1)/Discontinue", Ct);

        patch.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
        patch.Content.Headers.Allow.Should().Equal("GET");
        foreach (var response in new[] { get, delete })
        {
            response.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
            response.Content.Headers.Allow.Should().Equal("POST");
            (await ErrorOf(response)).Message.Should().Be("The action Discontinue answers POST only.");
        }
    }

    [Theory]
    [InlineData("/odata/PriceCount(minPrice=10)/$value")]
    [InlineData("/odata/PriceCount(minPrice=10)/$count")]
    [InlineData("/odata/PriceCount(minPrice=10)/Name")]
    public async Task Segment_after_a_function_is_404(string url)
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync(url, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var error = await ErrorOf(response);
        error.Code.Should().Be("NotFound");
        error.Message.Should().Be("Nothing can follow the operation PriceCount in the path.");
    }

    private static Task<ODataTestHost> TallyHostAsync()
    {
        var span = new RecordEntry<Span>(
            [
                new RecordMember<Span>("From", typeof(double), false, false, null, w => w.From),
                new RecordMember<Span>("To", typeof(double), true, false, null, w => w.To),
            ],
            v => new Span((double)v["From"]!, v.TryGetValue("To", out var to) ? (double?)to : null));
        return ODataTestHost.StartAsync(
            model: m => m.Function<Tally, TallyArgs, string>("Tally"),
            operations:
            [
                new OperationEntry<TallyArgs>(
                    "Tally",
                    typeof(Tally),
                    null,
                    [
                        new ParameterEntry("Status", typeof(ProductStatus), false, false, null),
                        new ParameterEntry("Counts", typeof(int), false, true, null),
                        new ParameterEntry("Window", typeof(Span), false, false, typeof(Span)),
                        new ParameterEntry("Note", typeof(string), true, false, null),
                    ],
                    [span],
                    false,
                    v => new TallyArgs(
                        (ProductStatus)v["Status"]!,
                        [.. ((System.Collections.IEnumerable)v["Counts"]!).Cast<int>()],
                        (Span)v["Window"]!,
                        v.TryGetValue("Note", out var note) ? (string?)note : null)),
            ],
            services: s => s.AddScoped<Tally>());
    }

    private static async Task<JsonDocument> Json(HttpResponseMessage response)
        => await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);

    private static async Task<(string? Code, string? Message)> ErrorOf(HttpResponseMessage response)
    {
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
        using var json = await Json(response);
        var error = json.RootElement.GetProperty("error");
        return (error.GetProperty("code").GetString(), error.GetProperty("message").GetString());
    }
}
