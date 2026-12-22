using System.Net;
using System.Text.Json;
using LittleMonkeyGene.OData.Tests.Models;
using LittleMonkeyGene.OData.Tests.Models.Sales;
using LittleMonkeyGene.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.OData.UriParser;

namespace LittleMonkeyGene.OData.Tests.Http;

/// <summary>
/// The two limits on what one expanded read may cost: the worst case of rows the projection could read, checked
/// before the query (<see cref="ODataOptions.MaxExpandRows"/>), and the entities one response writes, counted after it
/// (<see cref="ODataOptions.MaxEntitiesPerResponse"/>), which cuts the top-level page short with a next link.
/// </summary>
public sealed class ExpandCapTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Worst_case_multiplies_sibling_collections()
    {
        var tree = Tree("Customers?$expand=Orders,Addresses");

        ExpandCost.WorstCase(tree, rootTake: new ODataOptions().PageSize + 1).Should().Be(101L * 21 * 21);
    }

    [Fact]
    public void Worst_case_of_a_key_read_starts_at_one()
    {
        var tree = Tree("Customers(1)?$expand=Orders($top=20;$expand=Lines($top=20;$expand=Allocations($top=20)))");

        var worst = ExpandCost.WorstCase(tree, rootTake: 1);

        worst.Should().Be(21L * 21 * 21);
        worst.Should().BeLessThanOrEqualTo(new ODataOptions().MaxExpandRows);
    }

    [Fact]
    public async Task Two_sibling_collections_return_the_product_of_rows()
    {
        await using var host = await SalesHost.StartAsync();
        using (await GetAsync(host, "/odata/Customers(1)?$expand=Orders,Addresses"))
        {
        }

        var captured = host.Commands.Single(c => c.Text.Contains("Addresses", StringComparison.Ordinal));
        await using var command = host.Database.Connection.CreateCommand();
        command.CommandText = captured.Text;
        foreach (var (name, value) in captured.Parameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }

        var rows = 0;
        await using (var reader = await command.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
            {
                rows++;
            }
        }

        // 21 orders (the page and one more) times the 2 addresses the hook filter leaves visible.
        rows.Should().Be(21 * 2);
    }

    [Fact]
    public async Task Shape_over_the_worst_case_is_refused()
    {
        await using var host = await SalesHost.StartAsync(o => o.MaxExpandRows = 1_000);

        var response = await host.Client.GetAsync("/odata/Customers?$expand=Orders,Addresses", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var message = await MessageOf(response);
        message.Should().StartWith("$expand:").And.Contain("44541").And.Contain("MaxExpandRows (1000)");
    }

    [Fact]
    public async Task Shape_over_the_worst_case_is_refused_before_the_anchor_is_read()
    {
        await using var host = await SalesHost.StartAsync(o => o.MaxExpandRows = 1_000);

        var response = await host.Client.GetAsync("/odata/Customers(999)/Orders?$expand=Lines", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync(Ct));
        var message = await MessageOf(response);
        message.Should().StartWith("$expand:").And.Contain("2121").And.Contain("MaxExpandRows (1000)");
        host.Sql.Should().BeEmpty("a refusal is given before any SQL runs, the anchor's check included");
    }

    [Fact]
    public async Task Over_the_entity_cap_the_top_level_page_is_cut_short()
    {
        await using var host = await SalesHost.StartAsync(o =>
        {
            o.PageSize = 25;
            o.MaxEntitiesPerResponse = 25;
        });

        using var first = await GetAsync(host, "/odata/Customers?$expand=Orders($expand=Lines)");

        var customers = first.RootElement.GetProperty("value");
        customers.EnumerateArray().Select(c => c.GetProperty("Name").GetString()).Should().Equal("Ada");
        customers[0].GetProperty("Orders").GetArrayLength().Should().Be(20);
        customers[0].GetProperty("Orders")[0].GetProperty("Lines").GetArrayLength().Should().Be(3);
        var link = first.RootElement.GetProperty("@odata.nextLink").GetString()!;
        new Uri(link).Query.Should().Contain("$skip=1").And.Contain("$expand=");

        using var second = await GetAsync(host, link);
        second.RootElement.GetProperty("value").EnumerateArray().Select(c => c.GetProperty("Name").GetString()).Should().Equal("Bob");
        second.RootElement.TryGetProperty("@odata.nextLink", out _).Should().BeFalse();
    }

    [Fact]
    public async Task One_entity_over_the_cap_is_refused()
    {
        await using var host = await SalesHost.StartAsync(o =>
        {
            o.PageSize = 10;
            o.MaxEntitiesPerResponse = 10;
        });

        var response = await host.Client.GetAsync("/odata/Customers?$expand=Orders($expand=Lines)", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var message = await MessageOf(response);
        message.Should().StartWith("$expand:").And.Contain("one Customers").And.Contain("MaxEntitiesPerResponse (10)");
    }

    [Fact]
    public async Task One_entity_read_by_key_over_the_cap_is_refused()
    {
        await using var host = await SalesHost.StartAsync(o =>
        {
            o.PageSize = 10;
            o.MaxEntitiesPerResponse = 10;
        });

        // Ada, 10 orders and the 3 lines of order 1: 14 entities.
        var response = await host.Client.GetAsync("/odata/Customers(1)?$expand=Orders($expand=Lines)", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var message = await MessageOf(response);
        message.Should().Be(
            "$expand: one Customers with its expansions is more than MaxEntitiesPerResponse (10) entities; use a smaller nested $top or a narrower $expand.");
    }

    [Fact]
    public void Worst_case_saturates_at_the_largest_long()
    {
        // Five collections of 10,001 rows each per parent are 10^20 rows, more than a long holds, before the root's.
        var tree = Tree(
            "Customers?$expand=Orders($expand=Lines($expand=Allocations)),Addresses($expand=Customer($expand=Orders))",
            o =>
            {
                o.PageSize = ODataOptions.MaxPageSize;
                o.ExpandPageSize = ODataOptions.MaxPageSize;
            });

        ExpandCost.WorstCase(tree, rootTake: 1).Should().Be(long.MaxValue);
        ExpandCost.WorstCase(tree, rootTake: ODataOptions.MaxPageSize + 1).Should().Be(long.MaxValue);
    }

    [Fact]
    public async Task Cut_page_with_the_clients_top_links_to_the_rest_of_the_top()
    {
        await using var host = await SalesHost.StartAsync(o =>
        {
            o.PageSize = 25;
            o.MaxEntitiesPerResponse = 25;
        });

        // Ada with 20 orders and 3 lines is 24 entities; Bob would make 26, so the page ends after Ada.
        using var first = await GetAsync(host, "/odata/Customers?$top=2&$expand=Orders($expand=Lines)");

        first.RootElement.GetProperty("value").EnumerateArray().Select(c => c.GetProperty("Name").GetString()).Should().Equal("Ada");
        var link = first.RootElement.GetProperty("@odata.nextLink").GetString()!;
        new Uri(link).Query.Should().EndWith("&$skip=1&$top=1");

        using var second = await GetAsync(host, link);
        second.RootElement.GetProperty("value").EnumerateArray().Select(c => c.GetProperty("Name").GetString()).Should().Equal("Bob");
        second.RootElement.TryGetProperty("@odata.nextLink", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Entity_the_cap_cuts_away_does_not_need_a_nested_link_that_fits()
    {
        // Each ':' of a timestamp is %3A in the nested link but bare in the request, so the link outgrows the request.
        var placed = string.Join(" and ", Enumerable.Range(1, 8).Select(n => $"Placed ne 2026-01-{n:D2}T00:00:00Z"));
        var url = $"/odata/Customers?$orderby=Name desc&$expand=Orders($filter={placed};$select=Number)";
        int requestLength, linkLength;
        await using (var host = await SalesHost.StartAsync(o => o.PageSize = 10))
        {
            using var json = await GetAsync(host, url);
            var ada = json.RootElement.GetProperty("value")[1];
            requestLength = new Uri(host.Client.BaseAddress!, url).PathAndQuery.Length;
            linkLength = new Uri(ada.GetProperty("Orders@odata.nextLink").GetString()!).PathAndQuery.Length;
        }

        linkLength.Should().BeGreaterThan(requestLength);
        await using var limited = await SalesHost.StartAsync(o =>
        {
            o.PageSize = 10;
            o.MaxEntitiesPerResponse = 10;
            o.MaxUrlLength = (requestLength + linkLength) / 2;
        });

        // Bob and his order are 2 entities; Ada and 10 orders would make 13, so she is cut away with her too-long link.
        using var cut = await GetAsync(limited, url);

        cut.RootElement.GetProperty("value").EnumerateArray().Select(c => c.GetProperty("Name").GetString()).Should().Equal("Bob");
        new Uri(cut.RootElement.GetProperty("@odata.nextLink").GetString()!).Query.Should().EndWith("$skip=1");
    }

    [Fact]
    public void The_depth_limit_is_enforced_before_the_translator_goes_deeper()
    {
        // The parser is given more room than the endpoint's cap of 3, as a request that got past it would have. The
        // deepest level is Customer($top=1), a collection option on a single entity, which the translator refuses when
        // it reaches it: refused for its depth first, the translator never gets that far. ODataLib refuses more than
        // 100 nested query options while parsing (since 9.1), so the clause nests 82 deep: far past the cap, and short
        // of the parser's own limit.
        var text = string.Concat(Enumerable.Repeat("Orders($expand=Customer($expand=", 40)) + "Orders($expand=Customer($top=1))" + new string(')', 80);

        var act = () => Tree($"Customers?$expand={text}", parserDepth: 500);

        act.Should().Throw<ODataRequestException>()
            .Which.Message.Should().Be("$expand: the expansion 'Orders/Customer/Orders/Customer' is more than 3 navigations deep (ODataOptions.MaxExpandDepth).");
    }

    [Fact]
    public void The_expansion_count_is_enforced_while_translating()
    {
        var act = () => Tree("Customers?$expand=Orders($expand=Lines),Addresses,Gizmos", o => o.MaxExpandCount = 2);

        act.Should().Throw<ODataRequestException>()
            .Which.Message.Should().Be("$expand: the request expands more than 2 navigations in all (ODataOptions.MaxExpandCount).");
    }

    /// <summary>
    /// Translates the <c>$select</c> and <c>$expand</c> of a request on <c>Customers</c>, at the default options unless
    /// told otherwise.
    /// </summary>
    private static ExpandTree Tree(string relative, Action<ODataOptions>? configure = null, int? parserDepth = null)
    {
        var schema = EdmModelFactory.Build(ModelOf.Build<SalesContext>(), SalesOData.Sets, NullLogger.Instance, "LittleMonkeyGene.OData.Tests.Models");
        var root = new Uri("http://localhost/odata/");
        var parser = new ODataUriParser(schema.Model, root, new Uri(root, relative));
        if (parserDepth is { } depth)
        {
            parser.Settings.MaximumExpansionDepth = depth;
        }

        var clause = parser.ParseSelectAndExpand();
        var options = new ODataOptions();
        configure?.Invoke(options);
        return ExpandTranslator.Translate(
            schema,
            options,
            (EntitySet<Customer>)schema.FindSet(typeof(Customer))!,
            schema.Model.EntityContainer.FindEntitySet("Customers"),
            clause,
            limitInDatabase: true,
            new FilterBudget(options.MaxFilterNavigations));
    }

    private static async Task<string> MessageOf(HttpResponseMessage response)
    {
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
        return json.RootElement.GetProperty("error").GetProperty("message").GetString()!;
    }

    private static async Task<JsonDocument> GetAsync(SalesHost host, string url)
    {
        var response = await host.Client.GetAsync(url, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
    }
}
