using System.Net;
using System.Text.Json;
using LittleMonkeyGene.OData.Tests.Models;
using LittleMonkeyGene.OData.Tests.Models.Sales;
using LittleMonkeyGene.Testing;
using LittleMonkeyGene.Testing.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.OData.Edm;
using Microsoft.OData.UriParser;

namespace LittleMonkeyGene.OData.Tests.Http;

/// <summary>
/// Every expanded collection is paged: at most <c>min(ExpandPageSize, PageSize)</c> related entities per parent, and a
/// nested <c>@odata.nextLink</c> that addresses the rest by its full path with the expansion's own options. The
/// top-level next link keeps <c>$expand</c>.
/// </summary>
public sealed class ExpandPagingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Expanded_collection_is_paged()
    {
        await using var host = await SalesHost.StartAsync();

        using var json = await GetAsync(host, "/odata/Customers(1)?$expand=Orders");

        json.RootElement.GetProperty("Orders").GetArrayLength().Should().Be(20);
        PathAndQuery(NextLink(json.RootElement, "Orders")).Should().EndWith("/odata/Customers(1)/Orders?$skip=20");
    }

    [Fact]
    public async Task Parameter_alias_in_a_nested_filter_is_400_so_no_link_needs_it()
    {
        await using var host = await SalesHost.StartAsync(o => o.ExpandPageSize = 1);

        var response = await host.Client.GetAsync("/odata/Customers(1)?$expand=Orders($filter=Id gt @p)&@p=5", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var error = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        error.RootElement.GetProperty("error").GetProperty("message").GetString().Should().Be("$filter: ParameterAlias is not supported.");
    }

    [Fact]
    public async Task Parameter_alias_in_a_filter_is_400()
    {
        await using var host = await SalesHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Orders?$filter=Id gt @p&@p=5", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var error = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        error.RootElement.GetProperty("error").GetProperty("message").GetString().Should().Be("$filter: ParameterAlias is not supported.");
    }

    [Fact]
    public async Task Nested_link_carries_the_nested_options()
    {
        await using var host = await SalesHost.StartAsync();

        using var first = await GetAsync(
            host,
            "/odata/Customers(1)?$expand=Orders($filter=startswith(Number,'A');$orderby=Number desc;$select=Number;$expand=Lines;$count=true)");
        first.RootElement.GetProperty("Orders").EnumerateArray().Select(o => o.GetProperty("Number").GetString())
            .Should().Equal(Enumerable.Range(6, 20).Reverse().Select(n => $"A-{n:D2}"));
        using var next = await GetAsync(host, NextLink(first.RootElement, "Orders"));

        var orders = next.RootElement.GetProperty("value").EnumerateArray().ToList();
        orders.Select(o => o.GetProperty("Number").GetString()).Should().Equal("A-05", "A-04", "A-03", "A-02", "A-01");
        orders.Should().AllSatisfy(o => o.TryGetProperty("Lines", out _).Should().BeTrue());
        next.RootElement.GetProperty("@odata.count").GetInt32().Should().Be(25);
        next.RootElement.TryGetProperty("@odata.nextLink", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Nested_link_with_skip_and_top_leads_to_the_rest_of_the_top()
    {
        await using var host = await SalesHost.StartAsync();

        using var first = await GetAsync(host, "/odata/Customers(1)?$expand=Orders($orderby=Number;$skip=3;$top=21)");
        var link = NextLink(first.RootElement, "Orders");
        using var next = await GetAsync(host, link);

        Numbers(first.RootElement.GetProperty("Orders")).Should().Equal(Enumerable.Range(4, 20).Select(n => $"A-{n:D2}"));
        PathAndQuery(link).Should().EndWith("$skip=23&$top=1");
        Numbers(next.RootElement.GetProperty("value")).Should().Equal("A-24");
        next.RootElement.TryGetProperty("@odata.nextLink", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Nested_link_with_this_in_the_options_leads_to_the_next_page()
    {
        await using var host = await SalesHost.StartAsync();

        var options = Uri.EscapeDataString("$filter=startswith($this/Number,'A');$orderby=$this/Number desc;$skip=1;$top=22");
        using var first = await GetAsync(host, $"/odata/Customers(1)?$expand=Orders({options})");
        var link = NextLink(first.RootElement, "Orders");
        var response = await host.Client.GetAsync(link, Ct);

        Numbers(first.RootElement.GetProperty("Orders")).Should().Equal(Enumerable.Range(5, 20).Reverse().Select(n => $"A-{n:D2}"));
        response.StatusCode.Should().Be(HttpStatusCode.OK, $"{link}: {await response.Content.ReadAsStringAsync(Ct)}");
        using var next = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
        Numbers(next.RootElement.GetProperty("value")).Should().Equal("A-04", "A-03");
        next.RootElement.TryGetProperty("@odata.nextLink", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Nested_link_with_this_through_a_navigation_in_the_orderby_keeps_the_order()
    {
        await using var host = await SalesHost.StartAsync(o => o.ExpandPageSize = 1);

        // Line 3 has no item, which orders first; line 1's item is Bolt; line 2's item is hidden, which ranks last.
        var options = Uri.EscapeDataString("$orderby=$this/Item/Name");
        using var first = await GetAsync(host, $"/odata/Orders(1)?$expand=Lines({options})");
        var ids = first.RootElement.GetProperty("Lines").EnumerateArray().Select(l => l.GetProperty("Id").GetInt32()).ToList();
        var link = NextLink(first.RootElement, "Lines");
        while (true)
        {
            Uri.UnescapeDataString(PathAndQuery(link)).Should().Contain("$orderby=Item/Name").And.NotContain("$this");
            using var next = await GetAsync(host, link);
            ids.AddRange(Ids(next));
            if (!next.RootElement.TryGetProperty("@odata.nextLink", out var more))
            {
                break;
            }

            link = more.GetString()!;
        }

        ids.Should().Equal(3, 1, 2);
    }

    [Fact]
    public async Task Nested_link_with_this_inside_a_lambda_in_the_filter_leads_to_the_next_page()
    {
        await using var host = await SalesHost.StartAsync();

        // Order 1 has lines, all of its own; orders 2 and 3 have none and are not above 3: 23 orders remain.
        var options = Uri.EscapeDataString("$filter=Lines/any(l: l/OrderId eq $this/Id) or $this/Id gt 3");
        using var first = await GetAsync(host, $"/odata/Customers(1)?$expand=Orders({options})");
        var link = NextLink(first.RootElement, "Orders");
        using var next = await GetAsync(host, link);

        first.RootElement.GetProperty("Orders").EnumerateArray().Select(o => o.GetProperty("Id").GetInt32())
            .Should().Equal([1, .. Enumerable.Range(4, 19)]);
        Uri.UnescapeDataString(PathAndQuery(link)).Should().NotContain("$this").And.Contain("$it/Id");
        Ids(next).Should().Equal(23, 24, 25);
        next.RootElement.TryGetProperty("@odata.nextLink", out _).Should().BeFalse();
    }

    [Fact]
    public void Nested_option_with_a_node_the_translators_refuse_fails_loudly_rather_than_writing_this_into_a_link()
    {
        var schema = EdmModelFactory.Build(ModelOf.Build<SalesContext>(), SalesOData.Sets, NullLogger.Instance, "LittleMonkeyGene.OData.Tests.Models");
        var root = new Uri("http://localhost/odata/");
        var options = new ODataOptions();
        var tree = ExpandTranslator.Translate(
            schema,
            options,
            (EntitySet<Order>)schema.FindSet(typeof(Order))!,
            schema.Model.EntityContainer.FindEntitySet("Orders"),
            new ODataUriParser(schema.Model, root, new Uri(root, "Orders?$expand=Lines")).ParseSelectAndExpand(),
            limitInDatabase: true,
            new FilterBudget(options.MaxFilterNavigations));

        // $this inside an 'in', which FilterTranslator refuses with 400 before any read, so no request gets here.
        var clause = new ODataUriParser(schema.Model, root, new Uri(root, $"Orders?$expand=Lines($filter={Uri.EscapeDataString("$this/Id in (1,2)")})"))
            .ParseSelectAndExpand();
        var branch = tree.Root.Branches.Single() with { Item = clause.SelectedItems.OfType<ExpandedNavigationSelectItem>().Single() };
        var act = () => new ExpandLinks(options, root, "Orders(1)", requestIsCollection: false).Next([], branch, skip: 0, written: 20);

        act.Should().Throw<InvalidOperationException>().WithMessage("*In*");
    }

    [Fact]
    public async Task Every_nested_next_link_leads_to_the_next_page_until_the_end()
    {
        await using var host = await SalesHost.StartAsync();

        var quantities = new List<int>();
        var pending = new Queue<string>(["/odata/Orders(1)?$expand=Lines($expand=Allocations)"]);
        var lastPageHasLink = true;
        while (pending.TryDequeue(out var url))
        {
            using var json = await GetAsync(host, url);
            var links = new List<string>();
            Collect(json.RootElement, quantities, links);
            lastPageHasLink = links.Count > 0;
            foreach (var link in links)
            {
                pending.Enqueue(link);
            }
        }

        quantities.Should().Equal(Enumerable.Range(1, 22));
        lastPageHasLink.Should().BeFalse();
    }

    [Fact]
    public async Task Nested_link_uses_the_full_path()
    {
        await using var host = await SalesHost.StartAsync();

        using var json = await GetAsync(host, "/odata/Orders?$expand=Lines($expand=Allocations)");

        var line = json.RootElement.GetProperty("value")[0].GetProperty("Lines")[0];
        PathAndQuery(NextLink(line, "Allocations")).Should().StartWith("/odata/Orders(1)/Lines(1)/Allocations?");
    }

    [Fact]
    public async Task Nested_link_under_a_navigation_path()
    {
        await using var host = await SalesHost.StartAsync(o => o.ExpandPageSize = 2);

        using var json = await GetAsync(host, "/odata/Customers(1)/Orders?$expand=Lines");

        var link = NextLink(json.RootElement.GetProperty("value")[0], "Lines");
        PathAndQuery(link).Should().StartWith("/odata/Customers(1)/Orders(1)/Lines?").And.EndWith("$skip=2");
        using var next = await GetAsync(host, link);
        Ids(next).Should().Equal(3);
    }

    [Fact]
    public async Task Nested_link_after_a_reference_has_no_key_for_it()
    {
        await using var host = await SalesHost.StartAsync(o => o.ExpandPageSize = 2);

        using var json = await GetAsync(host, "/odata/Orders(1)/Lines?$expand=Order($expand=Lines)");

        var link = NextLink(json.RootElement.GetProperty("value")[0].GetProperty("Order"), "Lines");
        PathAndQuery(link).Should().StartWith("/odata/Orders(1)/Lines(1)/Order/Lines?");
        using var next = await GetAsync(host, link);
        Ids(next).Should().Equal(3);
    }

    [Fact]
    public async Task Nested_link_of_a_request_path_with_a_trailing_slash_has_no_empty_segment()
    {
        await using var host = await SalesHost.StartAsync();

        using var json = await GetAsync(host, "/odata/Customers/?$expand=Orders");

        var link = NextLink(json.RootElement.GetProperty("value")[0], "Orders");
        PathAndQuery(link).Should().Be("/odata/Customers(1)/Orders?$skip=20");
        using var next = await GetAsync(host, link);
        Numbers(next.RootElement.GetProperty("value")).Should().Equal("A-21", "A-22", "A-23", "A-24", "A-25");
    }

    [Theory]
    [InlineData("/odata/Customers", "Customers")]
    [InlineData("/odata/Customers/", "Customers")]
    [InlineData("/odata/Customers(1)/Orders", "Customers(1)/Orders")]
    public void Resource_path_is_the_request_path_after_the_service_root(string path, string expected)
        => ExpandReader.ResourcePath(new Uri("http://localhost/odata/"), path).Should().Be(expected);

    [Fact]
    public void Resource_path_outside_the_service_root_throws()
    {
        var act = () => ExpandReader.ResourcePath(new Uri("http://localhost/odata/"), "/other/Customers");

        act.Should().Throw<InvalidOperationException>().WithMessage("*'/other/Customers'*'/odata/'*");
    }

    [Fact]
    public void Composite_keys_are_written_as_name_value_pairs()
    {
        var ledger = EdmModelFactory.Build(ModelOf.Build<LedgerContext>(), LedgerOData.Sets, NullLogger.Instance, "LittleMonkeyGene.OData.Tests.Models");
        var widgets = EdmModelFactory.Build(ModelOf.Build<WidgetContext>(), KeyedWidgetOData.Sets, NullLogger.Instance, "LittleMonkeyGene.OData.Tests.Models");

        ExpandLinks.KeySegment(ledger.FindSet(typeof(LineItem))!, EntityType(ledger, "LineItems"), new LineItem { OrderNo = 1, LineNo = 2 })
            .Should().Be("(OrderNo=1,LineNo=2)");
        ExpandLinks.KeySegment(widgets.FindSet(typeof(Widget))!, EntityType(widgets, "Widgets"), new Widget { Code = "O'Brien" })
            .Should().Be("('O''Brien')");
    }

    [Fact]
    public void Key_of_an_instance_of_a_derived_type_is_read_as_the_set_type()
    {
        var widgets = EdmModelFactory.Build(ModelOf.Build<WidgetContext>(), KeyedWidgetOData.Sets, NullLogger.Instance, "LittleMonkeyGene.OData.Tests.Models");

        ExpandLinks.KeySegment(widgets.FindSet(typeof(Widget))!, EntityType(widgets, "Widgets"), new SpecialWidget { Code = "W1" })
            .Should().Be("('W1')");
    }

    [Fact]
    public async Task Nested_link_works_for_a_type_hidden_at_the_root()
    {
        await using var host = await SalesHost.StartAsync();

        using var root = await GetAsync(host, "/odata/OrderLines");
        using var json = await GetAsync(host, "/odata/Orders(1)?$expand=Lines($expand=Allocations)");
        var response = await host.Client.GetAsync(NextLink(json.RootElement.GetProperty("Lines")[0], "Allocations"), Ct);

        root.RootElement.GetProperty("value").GetArrayLength().Should().Be(0);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        using var next = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
        next.RootElement.GetProperty("value").EnumerateArray().Select(a => a.GetProperty("Quantity").GetInt32()).Should().Equal(21, 22);
    }

    [Fact]
    public async Task Nested_top_stops_the_link()
    {
        await using var host = await SalesHost.StartAsync();

        using var exact = await GetAsync(host, "/odata/Customers(1)?$expand=Orders($top=20)");
        using var more = await GetAsync(host, "/odata/Customers(1)?$expand=Orders($top=21)");

        exact.RootElement.TryGetProperty("Orders@odata.nextLink", out _).Should().BeFalse();
        PathAndQuery(NextLink(more.RootElement, "Orders")).Should().EndWith("$skip=20&$top=1");
    }

    [Fact]
    public async Task Expand_page_size_is_capped_by_page_size()
    {
        await using var host = await SalesHost.StartAsync(o => o.PageSize = 10);

        using var json = await GetAsync(host, "/odata/Customers(1)?$expand=Orders");

        json.RootElement.GetProperty("Orders").GetArrayLength().Should().Be(10);
    }

    [Fact]
    public async Task Root_next_link_keeps_expand()
    {
        await using var host = await SalesHost.StartAsync(o => o.PageSize = 10);

        using var first = await GetAsync(host, "/odata/Orders?$expand=Lines");
        var link = first.RootElement.GetProperty("@odata.nextLink").GetString()!;
        using var second = await GetAsync(host, link);

        new Uri(link).Query.Should().Contain("$expand=Lines");
        var orders = second.RootElement.GetProperty("value").EnumerateArray().ToList();
        orders.Select(o => o.GetProperty("Id").GetInt32()).Should().Equal(Enumerable.Range(11, 10));
        orders.Should().AllSatisfy(o => o.TryGetProperty("Lines", out _).Should().BeTrue());
    }

    [Fact]
    public async Task Too_long_a_next_link_is_refused()
    {
        const string url = "/odata/Customers?$expand=Orders($filter=Number ne 'xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx';$orderby=Number;$select=Number)";
        int requestLength, linkLength;
        await using (var host = await SalesHost.StartAsync())
        {
            using var json = await GetAsync(host, url);
            var link = NextLink(json.RootElement.GetProperty("value")[0], "Orders");
            requestLength = new Uri(host.Client.BaseAddress!, url).PathAndQuery.Length;
            linkLength = new Uri(link).PathAndQuery.Length;
        }

        linkLength.Should().BeGreaterThan(requestLength);
        var limit = (requestLength + linkLength) / 2;
        await using var limited = await SalesHost.StartAsync(o => o.MaxUrlLength = limit);
        var response = await limited.Client.GetAsync(url, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var error = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
        error.RootElement.GetProperty("error").GetProperty("message").GetString().Should().Contain($"longer than {limit}");
    }

    private static IEdmEntityType EntityType(ODataSchema schema, string set)
        => schema.Model.EntityContainer.FindEntitySet(set).EntityType;

    /// <summary>
    /// Gathers the quantities of every allocation in a response, wherever it is, and every nested next link.
    /// </summary>
    private static void Collect(JsonElement element, List<int> quantities, List<string> links)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                if (element.TryGetProperty("Warehouse", out _))
                {
                    quantities.Add(element.GetProperty("Quantity").GetInt32());
                }

                foreach (var property in element.EnumerateObject())
                {
                    if (property.Name.EndsWith("@odata.nextLink", StringComparison.Ordinal))
                    {
                        links.Add(property.Value.GetString()!);
                    }
                    else
                    {
                        Collect(property.Value, quantities, links);
                    }
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    Collect(item, quantities, links);
                }

                break;
        }
    }

    private static string NextLink(JsonElement parent, string navigation)
        => parent.TryGetProperty($"{navigation}@odata.nextLink", out var link)
            ? link.GetString()!
            : throw new InvalidOperationException($"No next link for {navigation} in {parent.GetRawText()}");

    private static string PathAndQuery(string link) => new Uri(link).PathAndQuery;

    private static List<string?> Numbers(JsonElement orders)
        => [.. orders.EnumerateArray().Select(o => o.GetProperty("Number").GetString())];

    private static List<int> Ids(JsonDocument json)
        => [.. json.RootElement.GetProperty("value").EnumerateArray().Select(e => e.GetProperty("Id").GetInt32())];

    private static async Task<JsonDocument> GetAsync(SalesHost host, string url)
    {
        var response = await host.Client.GetAsync(url, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
    }

    /// <summary>
    /// <see cref="Widget"/> with its string key <see cref="Widget.Code"/> described, so that its key can be written.
    /// </summary>
    private static class KeyedWidgetOData
    {
        public static IReadOnlyList<EntitySetEntry> Entries { get; } =
        [
            new EntitySetEntry<Widget>(
                "Widgets",
                () => new Widget(),
                null,
                [
                    new PropertyEntry<Widget, string>("Code", e => e.Code, e => e.Code, (e, v) => e.Code = v),
                    new PropertyEntry<Widget, string>("Label", e => e.Label, e => e.Label, (e, v) => e.Label = v),
                ],
                []),
        ];

        public static IReadOnlyList<EntitySet> Sets { get; } = EntitySets.Build(Entries, ODataProtocol.Instance);
    }

    /// <summary>
    /// A type derived from <see cref="Widget"/> that has no entity set of its own.
    /// </summary>
    private sealed class SpecialWidget : Widget
    {
    }
}
