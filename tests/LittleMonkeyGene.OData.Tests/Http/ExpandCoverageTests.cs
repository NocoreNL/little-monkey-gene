using System.Net;
using System.Text.Json;
using LittleMonkeyGene.Samples.Shop;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.OData.Tests.Http;

/// <summary>
/// Filter coverage of <c>$expand</c>: every navigation of the sample shop, as tenant 1, and the sales model's nested
/// links. A row a hook filter hides never appears in an expand, in a nested count or behind a nested next link.
/// </summary>
public sealed class ExpandCoverageTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Hidden_rows_never_appear_through_expand()
    {
        await using var shop = await ShopFactory.StartAsync();
        var products = await RootIdsAsync(shop, "Products");
        var categories = await RootIdsAsync(shop, "Categories");

        // Category.Products, then Product.Category from there.
        using var categoryProducts = await GetAsync(shop, "/odata/Categories?$expand=Products");
        using var twoLevelsDown = await GetAsync(shop, "/odata/Products?$expand=Category($expand=Products)");
        using var replaced = await GetAsync(shop, "/odata/Products?$expand=ReplacedBy");

        // Stock levels are nested-only and StockLevel.Product is hidden in the sample: reached through products only.
        using var stockLevels = await GetAsync(shop, "/odata/Products?$expand=StockLevels");

        categoryProducts.RootElement.GetProperty("value").EnumerateArray().Select(c => c.GetProperty("Id").GetInt32())
            .Should().BeSubsetOf(categories);
        IdsAt(categoryProducts, "Products").Should().NotBeEmpty().And.BeSubsetOf(products);

        IdsAt(twoLevelsDown, "Category").Should().NotBeEmpty().And.BeSubsetOf(categories);
        IdsAt(twoLevelsDown, "Category", "Products").Should().NotBeEmpty().And.BeSubsetOf(products);

        var stockOf = stockLevels.RootElement.GetProperty("value").EnumerateArray()
            .SelectMany(p => p.GetProperty("StockLevels").EnumerateArray().Select(s => s.GetProperty("ProductId").GetInt32()))
            .ToList();
        stockOf.Should().NotBeEmpty().And.BeSubsetOf(products);

        // The saw's replacement is tenant 2's drill: hidden, so null.
        var rows = replaced.RootElement.GetProperty("value").EnumerateArray().ToList();
        rows.Single(p => p.GetProperty("Id").GetInt32() == 2).GetProperty("ReplacedBy").ValueKind.Should().Be(JsonValueKind.Null);
        IdsAt(replaced, "ReplacedBy").Should().BeSubsetOf(products);

        // Nothing a filter hides is anywhere: the retired rake, the archive, tenant 2's drill and lantern.
        var all = IdsAt(twoLevelsDown).Concat(IdsAt(twoLevelsDown, "Category", "Products")).Concat(IdsAt(categoryProducts, "Products"))
            .Concat(stockOf);
        all.Should().NotContain([3, 4, 50]);
        IdsAt(twoLevelsDown, "Category").Should().NotContain(3);
    }

    [Fact]
    public async Task Hidden_category_is_null_through_product_category()
    {
        await using var shop = await ShopFactory.StartAsync();
        int archived;
        await using (var scope = shop.Services.CreateAsyncScope())
        {
            // Tenant 1's own product in the hidden archive: visible itself, its category not.
            var context = scope.ServiceProvider.GetRequiredService<ShopContext>();
            var product = new Product { Name = "Archived Anvil", Price = 40.0, TenantId = 1, CategoryId = 3 };
            context.Products.Add(product);
            await context.SaveChangesAsync(Ct);
            archived = product.Id;
        }

        using var json = await GetAsync(shop, "/odata/Products?$expand=Category");

        var rows = json.RootElement.GetProperty("value").EnumerateArray().ToList();
        rows.Single(p => p.GetProperty("Id").GetInt32() == archived).GetProperty("Category").ValueKind.Should().Be(JsonValueKind.Null);
        IdsAt(json, "Category").Should().NotBeEmpty().And.NotContain(3);
    }

    [Fact]
    public async Task Filtered_references_reached_from_an_unfiltered_root_stay_filtered()
    {
        // The sample's stock levels, an untenanted root with a reference to filtered products, are nested-only and lost
        // their way back to the product; the sales model's order lines, with no root filter here, stand in for them.
        await using var host = await SalesHost.StartAsync(linesAtRoot: true);

        using var response = await host.Client.GetAsync("/odata/OrderLines?$expand=Item,Order($expand=Customer($expand=Addresses))&$orderby=Id", Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        using var json = JsonDocument.Parse(body);

        var lines = json.RootElement.GetProperty("value").EnumerateArray().ToList();
        lines.Select(l => l.GetProperty("Id").GetInt32()).Should().Equal(1, 2, 3);

        // Line 1's bolt is visible, line 2's secret item is hidden by its filter, line 3 has none.
        lines[0].GetProperty("Item").GetProperty("Name").GetString().Should().Be("Bolt");
        lines[1].GetProperty("Item").ValueKind.Should().Be(JsonValueKind.Null);
        lines[2].GetProperty("Item").ValueKind.Should().Be(JsonValueKind.Null);

        // Two levels below the root, the customer's addresses keep their filter: Berlin is hidden.
        lines.Select(l => l.GetProperty("Order").GetProperty("Customer").GetProperty("Addresses").EnumerateArray()
                .Select(a => a.GetProperty("City").GetString()).Order(StringComparer.Ordinal).ToList())
            .Should().AllSatisfy(cities => cities.Should().Equal("Amsterdam", "Utrecht"));
    }

    [Fact]
    public async Task Hidden_rows_never_count()
    {
        await using var shop = await ShopFactory.StartAsync();
        var written = new Dictionary<int, int>();
        using var json = await GetAsync(shop, "/odata/Categories?$expand=Products($count=true)");

        foreach (var category in json.RootElement.GetProperty("value").EnumerateArray())
        {
            var id = category.GetProperty("Id").GetInt32();
            written[id] = category.GetProperty("Products").GetArrayLength();
            category.GetProperty("Products@odata.count").GetInt32().Should().Be(written[id]);
            category.TryGetProperty("Products@odata.nextLink", out _).Should().BeFalse();
        }

        // Tools: the hammer and the saw; Garden: the retired rake is hidden, so none; the archive is not listed.
        written.Should().Equal(new Dictionary<int, int> { [1] = 2, [2] = 0 });
    }

    [Fact]
    public async Task Hidden_rows_never_appear_behind_a_next_link()
    {
        await using var host = await SalesHost.StartAsync(o => o.ExpandPageSize = 1);

        var pages = new List<(string Url, int Rows, bool HasNext)>();
        var addresses = await FollowAsync(host, "/odata/Customers(1)?$expand=Addresses", pages);
        var lines = await FollowAsync(host, "/odata/Orders(1)?$expand=Lines($expand=Allocations)", pages);

        // A hidden row past the last visible one must not leave a next link on the last page, which would lead to an
        // empty one. FollowAsync follows every link, so each chain ends without one by construction; the assertion is
        // that every page a link leads to has rows.
        pages.Should().NotBeEmpty().And.AllSatisfy(page => page.Rows.Should().BePositive(page.Url));

        addresses.Where(e => e.TryGetProperty("City", out _)).Select(e => e.GetProperty("City").GetString())
            .Should().Equal("Amsterdam", "Utrecht");
        var allocations = lines.Where(e => e.TryGetProperty("Warehouse", out _)).Select(e => e.GetProperty("Id").GetInt32()).ToList();
        allocations.Should().Equal(Enumerable.Range(1, 22)).And.NotContain(23);

        // OrderLine is hidden at the root but visible through its order, with its links working.
        lines.Where(e => e.TryGetProperty("ItemId", out _)).Select(e => e.GetProperty("Id").GetInt32())
            .Should().Equal(1, 2, 3);
    }

    /// <summary>
    /// Reads the response and every nested next link it carries, transitively, and returns every JSON object in all
    /// of the bodies. Each page a link leads to is added to <paramref name="pages"/>, with its number of rows and
    /// whether it has a next link of its own.
    /// </summary>
    private static async Task<List<JsonElement>> FollowAsync(SalesHost host, string firstUrl, List<(string Url, int Rows, bool HasNext)> pages)
    {
        var objects = new List<JsonElement>();
        var pending = new Queue<string>([firstUrl]);
        while (pending.TryDequeue(out var url))
        {
            var response = await host.Client.GetAsync(url, Ct);
            response.StatusCode.Should().Be(HttpStatusCode.OK, $"{url}: {await response.Content.ReadAsStringAsync(Ct)}");

            // The documents stay alive for the elements; the test is short.
            var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
            if (!ReferenceEquals(url, firstUrl))
            {
                pages.Add((url, json.RootElement.GetProperty("value").GetArrayLength(), json.RootElement.TryGetProperty("@odata.nextLink", out _)));
            }

            Walk(json.RootElement, objects, pending);
        }

        return objects;
    }

    private static void Walk(JsonElement element, List<JsonElement> objects, Queue<string> links)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                objects.Add(element);
                foreach (var property in element.EnumerateObject())
                {
                    if (property.Name.EndsWith("@odata.nextLink", StringComparison.Ordinal))
                    {
                        links.Enqueue(property.Value.GetString()!);
                    }
                    else
                    {
                        Walk(property.Value, objects, links);
                    }
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    Walk(item, objects, links);
                }

                break;
        }
    }

    /// <summary>
    /// Gives the ids at a path below the rows of a collection response: through each navigation in turn, flattening
    /// collections; null references are skipped.
    /// </summary>
    private static List<int> IdsAt(JsonDocument json, params string[] path)
    {
        IEnumerable<JsonElement> current = json.RootElement.GetProperty("value").EnumerateArray();
        foreach (var step in path)
        {
            var name = step;
            current = [.. current.SelectMany(e => Flatten(e.GetProperty(name)))];
        }

        return [.. current.Select(e => e.GetProperty("Id").GetInt32())];
    }

    private static List<JsonElement> Flatten(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Array => [.. value.EnumerateArray()],
        JsonValueKind.Object => [value],
        _ => [],
    };

    private static async Task<HashSet<int>> RootIdsAsync(ShopFactory shop, string set)
    {
        using var json = await GetAsync(shop, $"/odata/{set}");
        return [.. IdsAt(json)];
    }

    private static async Task<JsonDocument> GetAsync(ShopFactory shop, string url)
    {
        var response = await shop.Client(tenant: "1").GetAsync(url, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
    }
}
