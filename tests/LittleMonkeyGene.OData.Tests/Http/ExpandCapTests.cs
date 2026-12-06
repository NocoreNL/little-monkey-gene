using System.Net;
using System.Text.Json;
using LittleMonkeyGene.OData.Tests.Models;
using LittleMonkeyGene.OData.Tests.Models.Sales;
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

    /// <summary>
    /// Translates the <c>$select</c> and <c>$expand</c> of a request on <c>Customers</c> at the default options.
    /// </summary>
    private static ExpandTree Tree(string relative)
    {
        var schema = EdmModelFactory.Build(ModelOf.Build<SalesContext>(), SalesOData.Sets, NullLogger.Instance, "LittleMonkeyGene.OData.Tests.Models");
        var root = new Uri("http://localhost/odata/");
        var clause = new ODataUriParser(schema.Model, root, new Uri(root, relative)).ParseSelectAndExpand();
        var options = new ODataOptions();
        return ExpandTranslator.Translate(
            schema,
            options,
            (ODataEntitySet<Customer>)schema.FindSet(typeof(Customer))!,
            schema.Model.EntityContainer.FindEntitySet("Customers"),
            clause,
            limitInDatabase: true,
            new FilterBudget(options.MaxFilterNavigationCount));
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
