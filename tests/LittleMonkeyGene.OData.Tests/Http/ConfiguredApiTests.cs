using System.Net;
using System.Text;
using System.Text.Json;
using LittleMonkeyGene.OData.Tests.Models.Sales;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene.OData.Tests.Http;

/// <summary>
/// The API configuration over OData: addresses are hidden, order lines and their allocations are nested-only, and an
/// order's customer is a hidden navigation. Order lines are readable at the root, so that only the configuration keeps
/// them from it.
/// </summary>
public sealed class ConfiguredApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Hidden_set_is_absent_from_metadata_and_404()
    {
        await using var host = await StartAsync();

        var metadata = await host.Client.GetStringAsync("/odata/$metadata", Ct);
        var addresses = await host.Client.GetAsync("/odata/Addresses", Ct);
        var customer = await host.Client.GetAsync("/odata/Orders(1)/Customer", Ct);
        var expand = await host.Client.GetAsync("/odata/Customers?$expand=Addresses", Ct);

        metadata.Should().NotContain("Address");
        addresses.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Message(addresses)).Should().Be("Resource not found for the segment 'Addresses'.");
        customer.StatusCode.Should().Be(HttpStatusCode.NotFound);
        expand.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Openapi_follows_the_configuration()
    {
        await using var host = await StartAsync();

        using var response = await host.Client.GetAsync("/odata/$openapi", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var text = await response.Content.ReadAsStringAsync(Ct);
        using var json = JsonDocument.Parse(text);
        var paths = json.RootElement.GetProperty("paths").EnumerateObject().Select(p => p.Name).ToList();

        // The hidden set and navigation are nowhere; the nested-only set is reached only through its navigations.
        text.Should().NotContain("Address").And.NotContain("Orders({Id})/Customer");
        paths.Should().Contain(["/Orders", "/Orders({Id})/Lines"]);
        paths.Should().NotContain(p => p.StartsWith("/OrderLines", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Nested_only_set_is_not_in_the_service_document()
    {
        await using var host = await StartAsync();

        using var json = await Json(await host.Client.GetAsync("/odata/", Ct));
        var metadata = await host.Client.GetStringAsync("/odata/$metadata", Ct);
        var lines = await host.Client.GetAsync("/odata/Orders(1)/Lines", Ct);

        var names = json.RootElement.GetProperty("value").EnumerateArray().Select(e => e.GetProperty("name").GetString()).ToList();
        names.Should().Contain("Orders").And.NotContain("OrderLines").And.NotContain("Addresses");

        // The set stays in $metadata as the target of the navigations that lead to it.
        metadata.Should().Contain("<EntitySet Name=\"OrderLines\"");
        lines.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("GET", "/odata/OrderLines")]
    [InlineData("GET", "/odata/OrderLines(1)")]
    [InlineData("GET", "/odata/OrderLines/$count")]
    [InlineData("GET", "/odata/OrderLines(1)/Order")]
    [InlineData("GET", "/odata/OrderLines/LineCount()")]
    [InlineData("GET", "/odata/OrderLines(1)/LineName()")]
    [InlineData("POST", "/odata/OrderLines")]
    [InlineData("PATCH", "/odata/OrderLines(1)")]
    [InlineData("PUT", "/odata/OrderLines(1)")]
    [InlineData("DELETE", "/odata/OrderLines(1)")]
    [InlineData("PATCH", "/odata/OrderLines(1)/Order")]
    [InlineData("GET", "/odata/orderlines(1)")]
    [InlineData("GET", "/odata/OrderLines(1)/Nope")]
    [InlineData("GET", "/odata/orderlines(1)/Nope")]
    [InlineData("GET", "/odata/orderlines%281%29")]
    [InlineData("GET", "/odata/OrderLines/LineCount()/Nope")]
    [InlineData("GET", "/odata/OrderLines(1)/LineName()/$count")]
    public async Task Nested_only_top_level_is_404_for_get_count_and_writes(string method, string path)
    {
        await using var host = await StartAsync();
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method != "GET" && method != "DELETE")
        {
            request.Content = new StringContent("""{"OrderId":1,"Quantity":9}""", Encoding.UTF8, "application/json");
        }

        var response = await host.Client.SendAsync(request, Ct);

        // Named as typed, so that /orderlines answers 'orderlines', as an unknown set would.
        var typed = Uri.UnescapeDataString(path.Split('/')[2]).Split('(')[0];
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Message(response)).Should().Be($"Resource not found for the segment '{typed}'.");
        await using var scope = host.Services.CreateAsyncScope();
        var lines = await scope.ServiceProvider.GetRequiredService<SalesContext>().OrderLines.OrderBy(l => l.Id).ToListAsync(Ct);
        lines.Select(l => (l.Id, l.Quantity)).Should().Equal((1, 3), (2, 5), (3, 7));
    }

    [Fact]
    public async Task Nested_only_message_is_the_unknown_segment_message()
    {
        await using var host = await StartAsync();

        var unknown = await host.Client.GetAsync("/odata/Nope", Ct);
        var keyed = await host.Client.GetAsync("/odata/nope(1)/Order", Ct);

        (await Message(unknown)).Should().Be("Resource not found for the segment 'Nope'.");
        (await Message(keyed)).Should().Be("Resource not found for the segment 'nope'.");
    }

    [Fact]
    public async Task Nested_only_is_readable_through_navigation_and_expand()
    {
        await using var host = await StartAsync();

        using var lines = await Json(await host.Client.GetAsync("/odata/Orders(1)/Lines?$orderby=Id", Ct));
        using var line = await Json(await host.Client.GetAsync("/odata/Orders(1)/Lines(2)", Ct));
        var count = await host.Client.GetStringAsync("/odata/Orders(1)/Lines/$count", Ct);
        using var expanded = await Json(await host.Client.GetAsync("/odata/Orders(1)?$expand=Lines($orderby=Id)", Ct));
        using var name = await Json(await host.Client.GetAsync("/odata/Orders(1)/Lines(2)/LineName()", Ct));
        using var sum = await Json(await host.Client.GetAsync("/odata/Orders(1)/Lines/LineCount()", Ct));

        Quantities(lines.RootElement).Should().Equal(3, 5, 7);
        line.RootElement.GetProperty("Quantity").GetInt32().Should().Be(5);
        count.Should().Be("3");
        Quantities(expanded.RootElement.GetProperty("Lines")).Should().Equal(3, 5, 7);
        name.RootElement.GetProperty("value").GetString().Should().Be("Line 2");
        sum.RootElement.GetProperty("value").GetInt32().Should().Be(3);
    }

    [Fact]
    public async Task Writes_through_a_navigation_to_nested_only_are_still_refused()
    {
        await using var host = await StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Patch, "/odata/Orders(1)/Lines(1)")
        {
            Content = new StringContent("""{"Quantity":9}""", Encoding.UTF8, "application/json"),
        };

        var response = await host.Client.SendAsync(request, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Message(response)).Should().Be("Writes through a navigation are not supported; address the entity through its own entity set.");
    }

    [Fact]
    public async Task Filter_across_nested_only_navigation_works()
    {
        await using var host = await StartAsync();

        using var json = await Json(await host.Client.GetAsync("/odata/Orders?$filter=Lines/any(l: l/Quantity gt 6)&$select=Id", Ct));

        json.RootElement.GetProperty("value").EnumerateArray().Select(e => e.GetProperty("Id").GetInt32()).Should().Equal(1);
    }

    [Fact]
    public async Task Filter_across_nested_only_navigation_applies_its_filters()
    {
        // Allocations are nested-only too; EmptyAllocationFilter hides allocation 23, the only one with quantity 0.
        await using var host = await StartAsync();

        using var one = await Json(await host.Client.GetAsync("/odata/Orders(1)/Lines?$filter=Allocations/any(a: a/Quantity eq 1)&$select=Id", Ct));
        using var zero = await Json(await host.Client.GetAsync("/odata/Orders(1)/Lines?$filter=Allocations/any(a: a/Quantity eq 0)&$select=Id", Ct));

        one.RootElement.GetProperty("value").EnumerateArray().Select(e => e.GetProperty("Id").GetInt32()).Should().Equal(1);
        zero.RootElement.GetProperty("value").EnumerateArray().Should().BeEmpty();
    }

    [Theory]
    [InlineData("$root/OrderLines(1)/Quantity eq 3")]
    [InlineData("$root/OrderLines/$count gt 0")]
    [InlineData("$root/orderlines(1)/Quantity eq 3")]
    [InlineData("$root/Orders(1)/Number eq 'A-01'")]
    public async Task Root_path_in_a_filter_is_refused_for_every_set(string filter)
    {
        // The filter translator refuses $root whatever set it starts at, so a nested-only set is not reached through it,
        // and the answer does not tell a nested-only set from an exposed one.
        await using var host = await StartAsync();

        var response = await host.Client.GetAsync($"/odata/Orders?$filter={Uri.EscapeDataString(filter)}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Message(response)).Should().Be("$filter: RootPath is not supported.");
    }

    [Fact]
    public async Task Composable_function_returning_nested_only_type_is_served()
    {
        await using var host = await StartAsync();

        using var cheap = await Json(await host.Client.GetAsync("/odata/CheapLines()?$orderby=Id", Ct));
        var count = await host.Client.GetStringAsync("/odata/CheapLines()/$count?$filter=Quantity gt 3", Ct);

        Quantities(cheap.RootElement).Should().Equal(3, 5);
        count.Should().Be("1");
    }

    [Fact]
    public async Task Function_returning_nested_only_type_is_expanded_through_the_filters()
    {
        // Core reads the list once after the body, by key from the nested-only set, projected by the expansion: the
        // filters of the lines and of what they expand still apply. A hidden navigation stays refused.
        await using var host = await StartAsync();

        using var items = await Json(await host.Client.GetAsync("/odata/TopLines()?$expand=Item", Ct));
        using var allocations = await Json(await host.Client.GetAsync("/odata/TopLines()?$expand=Allocations($filter=Quantity le 1;$select=Id)&$select=Id", Ct));
        var hidden = await host.Client.GetAsync("/odata/TopLines()?$expand=Order($expand=Customer)", Ct);

        var lines = items.RootElement.GetProperty("value").EnumerateArray().ToList();
        lines.Select(l => l.GetProperty("Id").GetInt32()).Should().Equal(3, 2, 1);
        lines.Select(l => l.GetProperty("Item").ValueKind == JsonValueKind.Null ? null : l.GetProperty("Item").GetProperty("Name").GetString())
            .Should().Equal(null, null, "Bolt");
        var lineOne = allocations.RootElement.GetProperty("value").EnumerateArray().Last();
        lineOne.GetProperty("Allocations").EnumerateArray().Select(a => a.GetProperty("Id").GetInt32()).Should().Equal(1);
        hidden.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Function_result_with_expand_is_read_once_after_the_body()
    {
        // The function's body reads the lines; Core then reads them once more, projected by the expansion. The endpoint
        // reads nothing of its own.
        await using var host = await StartAsync();

        using var items = await Json(await host.Client.GetAsync("/odata/TopLines()?$expand=Item", Ct));

        items.RootElement.GetProperty("value").EnumerateArray().Select(l => l.GetProperty("Id").GetInt32()).Should().Equal(3, 2, 1);
        host.Sql.Should().HaveCount(2);
    }

    [Fact]
    public async Task Refused_expand_of_a_function_result_is_400_before_the_body_runs()
    {
        // The URI parser accepts the reference; the endpoint's translation of $expand refuses it. That translation comes
        // before the function is invoked, so the refusal reads nothing: not even the body's read.
        await using var host = await StartAsync();

        var refused = await host.Client.GetAsync("/odata/TopLines()?$expand=Item/$ref", Ct);

        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Message(refused)).Should().Be("$expand: 'Item/$ref' is not supported; expand the navigation itself.");
        host.Sql.Should().BeEmpty();
    }

    [Fact]
    public async Task No_warning_for_configured_omissions()
    {
        await using var host = await StartAsync();

        await host.Client.GetAsync("/odata/$metadata", Ct);

        var warnings = host.Logs.Entries
            .Where(e => e.Level == LogLevel.Warning && e.Message.StartsWith("OData model of SalesContext:", StringComparison.Ordinal))
            .Select(e => e.Message)
            .ToList();
        warnings.Should().NotContain(m => m.Contains("Address", StringComparison.Ordinal));
        warnings.Should().NotContain(m => m.Contains("'Customer' of entity type Order", StringComparison.Ordinal));
        warnings.Should().NotContain(m => m.Contains("OrderLine", StringComparison.Ordinal));
    }

    private static Task<SalesHost> StartAsync()
        => SalesHost.StartAsync(
            model: m => m
                .Function<CheapLines, NoArgs, IQueryable<OrderLine>>("CheapLines")
                .Function<TopLines, NoArgs, IReadOnlyList<OrderLine>>("TopLines")
                .BoundFunction<LineName, OrderLine, NoArgs, string>("LineName")
                .CollectionFunction<LineCount, OrderLine, NoArgs, int>("LineCount")
                .Configure(static r => new ApiConfiguration<SalesContext>(r)
                    .Hide(db => db.Addresses)
                    .NestedOnly(db => db.OrderLines)
                    .NestedOnly(db => db.Allocations)
                    .Hide<Order>(o => o.Customer)),
            operations:
            [
                new OperationEntry<NoArgs>("CheapLines", typeof(CheapLines), null, [], [], false, _ => NoArgs.Value),
                new OperationEntry<NoArgs>("TopLines", typeof(TopLines), null, [], [], false, _ => NoArgs.Value),
                new OperationEntry<NoArgs>("LineName", typeof(LineName), typeof(OrderLine), [], [], false, _ => NoArgs.Value),
                new OperationEntry<NoArgs>("LineCount", typeof(LineCount), typeof(OrderLine), [], [], false, _ => NoArgs.Value),
            ],
            services: s => s.AddScoped<CheapLines>().AddScoped<TopLines>().AddScoped<LineName>().AddScoped<LineCount>(),
            linesAtRoot: true);

    private static List<int> Quantities(JsonElement element)
    {
        var items = element.ValueKind == JsonValueKind.Array ? element : element.GetProperty("value");
        return [.. items.EnumerateArray().Select(e => e.GetProperty("Quantity").GetInt32())];
    }

    private static async Task<JsonDocument> Json(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
    }

    private static async Task<string?> Message(HttpResponseMessage response)
    {
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
        return json.RootElement.GetProperty("error").GetProperty("message").GetString();
    }

    /// <summary>
    /// A composable function over the order lines with a quantity below 6, which reads them at the root.
    /// </summary>
    public sealed class CheapLines : IFunction<NoArgs, IQueryable<OrderLine>>
    {
        public IQueryable<OrderLine> Invoke(NoArgs args, FunctionContext context)
            => context.Query.Set<OrderLine>().Where(l => l.Quantity < 6);
    }

    /// <summary>
    /// A function returning the order lines as a list, the largest quantity first, which reads them at the root.
    /// </summary>
    public sealed class TopLines : IFunction<NoArgs, IReadOnlyList<OrderLine>>
    {
        public IReadOnlyList<OrderLine> Invoke(NoArgs args, FunctionContext context)
            => [.. context.Query.Set<OrderLine>().OrderByDescending(l => l.Quantity)];
    }

    /// <summary>
    /// A function bound to one order line.
    /// </summary>
    public sealed class LineName : IBoundFunction<OrderLine, NoArgs, string>
    {
        public string Invoke(OrderLine entity, NoArgs args, FunctionContext context) => $"Line {entity.Id}";
    }

    /// <summary>
    /// A function bound to a collection of order lines.
    /// </summary>
    public sealed class LineCount : ICollectionFunction<OrderLine, NoArgs, int>
    {
        public int Invoke(IQueryable<OrderLine> entities, NoArgs args, FunctionContext context) => entities.Count();
    }
}
