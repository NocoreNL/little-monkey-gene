using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using LittleMonkeyGene.GraphQL.Tests.Http;
using LittleMonkeyGene.Samples.Shop;
using LittleMonkeyGene.Samples.Tenancy;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.GraphQL.Tests.Parity;

/// <summary>
/// The sample's <see cref="ShopContext.ConfigureApi"/> asked of its <c>Program</c> as tenant 1 through OData, GraphQL
/// and the in-process API: the hidden audit trail is absent from all three, the nested-only stock levels have no
/// top-level set or writes on any of them and are read alike through <see cref="Product.StockLevels"/>, the hidden
/// <see cref="StockLevel.Product"/> is refused by all three, and the hidden <see cref="Product.CostPrice"/> is in no
/// document or response of any of them. The database is read past the API, as an operation's <c>ctx.Db</c> reads it, to
/// show what is left.
/// </summary>
public sealed class ConfiguredApiParityTests
{
    private const int Hammer = 1;

    /// <summary>
    /// The hidden property's name over OData and in-process; GraphQL camel-cases it.
    /// </summary>
    private const string CostPrice = "CostPrice";

    /// <summary>
    /// An unknown property's name of the same length as <see cref="CostPrice"/>, so that GraphQL locations match.
    /// </summary>
    private const string NoSuchOne = "NoSuchOne";

    /// <summary>
    /// The seeded cost prices of tenant 1's products and of tenant 2's, as they appear in a response if they leak.
    /// </summary>
    private static readonly string[] CostPrices = ["6.4271", "13.5829", "21.7163", "9.3517", "4.8293"];

    private static readonly ClaimsPrincipal Alice = new(new ClaimsIdentity([new Claim(ClaimTypes.Name, "alice")], "test"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Hidden_audit_trail_is_absent_alike()
    {
        await using var shop = await ShopFactory.StartAsync();
        await using (var scope = shop.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ShopContext>();
            context.AuditEntries.Add(new AuditEntry { ProductId = Hammer, Changed = "Price", User = "alice", At = DateTimeOffset.UtcNow });
            await context.SaveChangesAsync(Ct);
        }

        var client = shop.Client();
        using var set = await client.GetAsync("/odata/AuditEntries", Ct);
        using var keyed = await client.GetAsync("/odata/AuditEntries(1)", Ct);
        using var insert = await PostAsync(client, "/odata/AuditEntries", """{"ProductId":1,"Changed":"Name"}""");
        var metadata = await client.GetStringAsync("/odata/$metadata", Ct);
        var serviceDocument = await ServiceDocumentSetsAsync(client);
        var query = await GraphQLFieldNamesAsync(shop, "Query");
        var mutation = await GraphQLFieldNamesAsync(shop, "Mutation");
        var type = await GraphQLTypeAsync(shop, "AuditEntry");
        var read = await InProcessAsync(shop, caller => caller.Query<AuditEntry>().ToListAsync(Ct));
        var written = await InProcessAsync(shop, caller => caller.InsertAsync(new AuditEntry { ProductId = Hammer, Changed = "Name" }, Ct));

        foreach (var response in new[] { set, keyed, insert })
        {
            response.StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await ODataMessageAsync(response)).Should().Be("Resource not found for the segment 'AuditEntries'.");
        }

        metadata.Should().NotContain("AuditEntr");
        serviceDocument.Should().NotContain("AuditEntries");
        query.Should().NotContain(f => f.StartsWith("auditEntr", StringComparison.Ordinal));
        mutation.Should().NotContain(f => f.Contains("AuditEntry", StringComparison.Ordinal));
        type.ValueKind.Should().Be(JsonValueKind.Null);
        foreach (var problem in new[] { read.Problem, written.Problem })
        {
            problem!.Kind.Should().Be(ProblemKind.NotFound);
            problem.Message.Should().Be("There is no entity set of AuditEntry.");
        }

        (await AuditAsync(shop)).Should().Equal("1 Price alice");
    }

    [Fact]
    public async Task Hooks_write_the_hidden_audit_trail_alike()
    {
        var odata = await OnFreshShopAsync(async shop =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Patch, $"/odata/Products({Hammer})")
            {
                Content = new StringContent("""{"Price":11}""", Encoding.UTF8, "application/json"),
            };
            using var response = await shop.Client().SendAsync(request, Ct);
            response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync(Ct));
        });
        var graphQL = await OnFreshShopAsync(async shop =>
        {
            var response = await shop.Client().QueryAsync($"mutation {{ updateProduct(input: {{ id: {Hammer}, price: 11 }}) {{ product {{ price }} }} }}", cancellationToken: Ct);
            response.ErrorList.Should().BeEmpty();
        });
        var inProcess = await OnFreshShopAsync(async shop =>
        {
            var result = await InProcessAsync(shop, caller => caller.UpdateAsync<Product>(Hammer, c => c.Set(p => p.Price, 11.0), cancellationToken: Ct));
            result.IsSuccess.Should().BeTrue();
        });

        odata.Should().Equal("1 Price alice");
        graphQL.Should().Equal(odata);
        inProcess.Should().Equal(odata);
    }

    [Fact]
    public async Task Nested_only_stock_levels_have_no_top_level_set_alike()
    {
        await using var shop = await ShopFactory.StartAsync();
        var before = await StockAsync(shop);

        var client = shop.Client();
        using var set = await client.GetAsync("/odata/StockLevels", Ct);
        using var keyed = await client.GetAsync("/odata/StockLevels(ProductId=1,Warehouse='North')", Ct);
        using var count = await client.GetAsync("/odata/StockLevels/$count", Ct);
        using var insert = await PostAsync(client, "/odata/StockLevels", """{"ProductId":1,"Warehouse":"East","Quantity":7}""");
        using var patch = await SendAsync(client, HttpMethod.Patch, "/odata/StockLevels(ProductId=1,Warehouse='North')", """{"Quantity":9}""");
        using var put = await SendAsync(client, HttpMethod.Put, "/odata/StockLevels(ProductId=1,Warehouse='North')", """{"ProductId":1,"Warehouse":"North","Quantity":9}""");
        using var delete = await SendAsync(client, HttpMethod.Delete, "/odata/StockLevels(ProductId=1,Warehouse='North')", null);
        var serviceDocument = await ServiceDocumentSetsAsync(client);
        var query = await GraphQLFieldNamesAsync(shop, "Query");
        var mutation = await GraphQLFieldNamesAsync(shop, "Mutation");
        var root = await shop.Client().QueryAsync("{ stockLevels { nodes { warehouse } } }", cancellationToken: Ct);
        var create = await shop.Client().QueryAsync(
            """mutation { createStockLevel(input: { productId: 1, warehouse: "East", quantity: 7 }) { productId } }""",
            cancellationToken: Ct);
        var read = await InProcessAsync(shop, caller => caller.Query<StockLevel>().ToListAsync(Ct));
        var written = await InProcessAsync(shop, caller => caller.InsertAsync(new StockLevel { ProductId = Hammer, Warehouse = "East", Quantity = 7 }, Ct));
        var updated = await InProcessAsync(shop, caller => caller.UpdateAsync<StockLevel>(new object[] { Hammer, "North" }, c => c.Set(s => s.Quantity, 9), cancellationToken: Ct));
        var replaced = await InProcessAsync(shop, caller => caller.ReplaceAsync(new StockLevel { ProductId = Hammer, Warehouse = "North", Quantity = 9 }, cancellationToken: Ct));
        var deleted = await InProcessAsync(shop, caller => caller.DeleteAsync<StockLevel>(new object[] { Hammer, "North" }, cancellationToken: Ct));

        foreach (var response in new[] { set, keyed, count, insert, patch, put, delete })
        {
            response.StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await ODataMessageAsync(response)).Should().Be("Resource not found for the segment 'StockLevels'.");
        }

        serviceDocument.Should().Equal("Categories", "Products", "Suppliers");
        query.Should().Contain(["products", "product"]).And.NotContain(["stockLevels", "stockLevel"]);
        mutation.Should().Contain("updateProduct").And.NotContain(["createStockLevel", "updateStockLevel", "deleteStockLevel"]);
        root.ErrorList.Should().ContainSingle().Which.GetProperty("message").GetString().Should().Contain("stockLevels");
        create.ErrorList.Should().ContainSingle().Which.GetProperty("message").GetString().Should().Contain("createStockLevel");
        foreach (var problem in new[] { read.Problem, written.Problem, updated.Problem, replaced.Problem, deleted.Problem })
        {
            problem!.Kind.Should().Be(ProblemKind.NotFound);
            problem.Message.Should().Be("There is no entity set of StockLevel.");
        }

        (await StockAsync(shop)).Should().Equal(before);
    }

    [Fact]
    public async Task Nested_only_stock_levels_read_through_products_alike()
    {
        await using var shop = await ShopFactory.StartAsync();

        // Only the stock of the hammer and the saw, the products tenant 1 sees.
        var expected = new[] { "1 North 5", "1 South 0", "2 North 3" };

        using var path = await ODataJsonAsync(shop, $"/odata/Products({Hammer})/StockLevels?$orderby=Warehouse");
        using var expand = await ODataJsonAsync(shop, "/odata/Products?$expand=StockLevels($orderby=Warehouse)&$orderby=Id&$select=Id");
        using var one = await ODataJsonAsync(shop, $"/odata/Products({Hammer})/StockLevels(ProductId={Hammer},Warehouse='North')");
        var graphQL = await shop.Client().QueryAsync(
            """
            {
              products(order: { id: ASC }) { nodes { id stockLevels { productId warehouse quantity } } }
              stocked: products(where: { stockLevels: { some: { quantity: { gt: 4 } } } }) { nodes { id } }
            }
            """,
            cancellationToken: Ct);
        var inProcess = await InProcessAsync(shop, caller => caller.Query<Product>().SelectMany(p => p.StockLevels)
            .OrderBy(s => s.ProductId).ThenBy(s => s.Warehouse).ToListAsync(Ct));
        var stocked = await InProcessAsync(shop, caller => caller.Query<Product>().Where(p => p.StockLevels.Any(s => s.Quantity > 4)).ToListAsync(Ct));

        path.RootElement.GetProperty("value").EnumerateArray().Select(ODataLevel).Should().Equal(expected.Take(2));
        expand.RootElement.GetProperty("value").EnumerateArray()
            .SelectMany(p => p.GetProperty("StockLevels").EnumerateArray().Select(ODataLevel)).Should().Equal(expected);
        ODataLevel(one.RootElement).Should().Be("1 North 5");
        graphQL.ErrorList.Should().BeEmpty();
        graphQL.Data.GetProperty("products").GetProperty("nodes").EnumerateArray()
            .SelectMany(p => p.GetProperty("stockLevels").EnumerateArray()
                .Select(s => $"{s.GetProperty("productId").GetInt32()} {s.GetProperty("warehouse").GetString()} {s.GetProperty("quantity").GetInt32()}"))
            .Order(StringComparer.Ordinal).Should().Equal(expected);
        graphQL.Data.GetProperty("stocked").GetProperty("nodes").EnumerateArray().Select(p => p.GetProperty("id").GetInt32()).Should().Equal(Hammer);
        inProcess.IsSuccess.Should().BeTrue();
        inProcess.Value.Select(s => $"{s.ProductId} {s.Warehouse} {s.Quantity}").Should().Equal(expected);
        stocked.Value.Select(p => p.Id).Should().Equal(Hammer);
    }

    [Fact]
    public async Task Hidden_navigation_from_stock_level_to_product_is_refused_alike()
    {
        await using var shop = await ShopFactory.StartAsync();

        var client = shop.Client();
        using var path = await client.GetAsync($"/odata/Products({Hammer})/StockLevels(ProductId={Hammer},Warehouse='North')/Product", Ct);
        using var expand = await client.GetAsync($"/odata/Products({Hammer})?$expand=StockLevels($expand=Product)", Ct);
        using var filter = await client.GetAsync($"/odata/Products({Hammer})/StockLevels?$filter=Product/Name eq 'Hammer'", Ct);
        var metadata = await client.GetStringAsync("/odata/$metadata", Ct);
        var fields = await GraphQLFieldNamesAsync(shop, "StockLevel");
        var selected = await shop.Client().QueryAsync($"{{ product(id: {Hammer}) {{ stockLevels {{ product {{ name }} }} }} }}", cancellationToken: Ct);
        var hop = () => InProcessAsync(shop, caller => caller.Query<Product>().SelectMany(p => p.StockLevels).Select(s => s.Product).ToListAsync(Ct));
        var where = () => InProcessAsync(shop, caller => caller.Query<Product>().SelectMany(p => p.StockLevels).Where(s => s.Product.Name == "Hammer").ToListAsync(Ct));

        path.StatusCode.Should().Be(HttpStatusCode.NotFound);
        expand.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        filter.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        metadata.Should().Contain("<EntityType Name=\"StockLevel\"").And.Contain("<NavigationProperty Name=\"StockLevels\"");
        StockLevelElement(metadata).Should().NotContain("NavigationProperty");
        fields.Should().Contain(["productId", "warehouse", "quantity"]).And.NotContain("product");
        selected.ErrorList.Should().ContainSingle().Which.GetProperty("message").GetString().Should().Contain("product");
        await hop.Should().ThrowAsync<NotSupportedException>();
        await where.Should().ThrowAsync<NotSupportedException>().WithMessage("*the navigation StockLevel.Product is not registered in the API model*");
    }

    [Fact]
    public async Task Hidden_cost_price_is_in_no_document_or_response()
    {
        await using var shop = await ShopFactory.StartAsync();
        var client = shop.Client();

        var documents = new[]
        {
            await client.GetStringAsync("/odata/$metadata", Ct),
            await client.GetStringAsync("/odata/$openapi", Ct),
            await client.GetStringAsync("/graphql?sdl", Ct),
        };
        var odata = new List<string>();
        foreach (var path in new[]
        {
            "/odata/Products",
            $"/odata/Products({Hammer})",
            "/odata/Products?$select=*&$filter=Price gt 5&$orderby=Price desc",
            "/odata/Categories(1)?$expand=Products($expand=ReplacedBy)",
            "/odata/CheapProducts(maxPrice=25)",
        })
        {
            using var response = await client.GetAsync(path, Ct);
            var body = await response.Content.ReadAsStringAsync(Ct);
            response.StatusCode.Should().Be(HttpStatusCode.OK, body);
            odata.Add(body);
        }

        var graphQL = await GraphQLBodyAsync(
            client,
            "{ products { nodes { id name price replacedBy { id price } } } product(id: 1) { id price } cheapProducts(maxPrice: 25) { nodes { id price } } }");
        var read = await InProcessAsync(shop, caller => caller.Query<Product>().ToListAsync(Ct));
        var cheap = await InProcessAsync(shop, caller => caller.CheapProducts(new CheapProductsArgs(25)).ToListAsync(Ct));
        var one = await InProcessAsync(shop, caller => caller.Query<Product>().Where(p => p.Id == Hammer).FirstOrDefaultAsync(Ct));

        // The control: the database, read as an operation's ctx.Db reads it, holds the seeded cost prices.
        (await CostPricesAsync(shop)).Should().Contain((Hammer, 6.4271m)).And.Contain((2, 13.5829m));
        documents[0].Should().Contain("<Property Name=\"Price\"");
        documents[1].Should().Contain("\"Price\"");
        documents[2].Should().Contain("price: Float!");
        graphQL.Should().Contain("\"price\":10");
        odata.Should().AllSatisfy(body => body.Should().Contain("\"Price\":"));
        foreach (var text in documents.Concat(odata).Append(graphQL))
        {
            text.Should().NotContainAny(["CostPrice", "costPrice"]).And.NotContainAny(CostPrices);
        }

        read.Value.Should().NotBeEmpty().And.AllSatisfy(p => p.CostPrice.Should().BeNull());
        cheap.Value.Should().NotBeEmpty().And.AllSatisfy(p => p.CostPrice.Should().BeNull());
        one.Value!.CostPrice.Should().BeNull();
    }

    [Fact]
    public async Task Hidden_cost_price_is_refused_as_an_unknown_name()
    {
        await using var shop = await ShopFactory.StartAsync();
        var client = shop.Client();

        // The control: each request succeeds without the name.
        (await client.GetAsync("/odata/Products?$select=Name&$filter=Price gt 1&$orderby=Price", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        using (var patched = await SendAsync(client, HttpMethod.Patch, $"/odata/Products({Hammer})", """{"Price":12}"""))
        {
            patched.IsSuccessStatusCode.Should().BeTrue();
        }

        (await client.QueryAsync("{ products(where: { price: { gt: 1 } }, order: { price: ASC }) { nodes { name } } }", cancellationToken: Ct)).ErrorList.Should().BeEmpty();

        foreach (var template in new[] { "/odata/Products?$select={0}", "/odata/Products?$filter={0} gt 1", "/odata/Products?$orderby={0}" })
        {
            using var hidden = await client.GetAsync(string.Format(CultureInfo.InvariantCulture, template, CostPrice), Ct);
            using var unknown = await client.GetAsync(string.Format(CultureInfo.InvariantCulture, template, NoSuchOne), Ct);
            await ShouldAnswerAlikeAsync(hidden, unknown);
        }

        using (var hidden = await SendAsync(client, HttpMethod.Patch, $"/odata/Products({Hammer})", $$"""{"{{CostPrice}}":1}"""))
        using (var unknown = await SendAsync(client, HttpMethod.Patch, $"/odata/Products({Hammer})", $$"""{"{{NoSuchOne}}":1}"""))
        {
            await ShouldAnswerAlikeAsync(hidden, unknown);
        }

        foreach (var template in new[]
        {
            "{ products { nodes { name {0} } } }",
            "{ products(where: { {0}: { gt: 1 } }) { nodes { name } } }",
            "{ products(order: { {0}: ASC }) { nodes { name } } }",
            "mutation { updateProduct(input: { id: 1, {0}: 1 }) { product { name } } }",
        })
        {
            var hidden = await GraphQLBodyAsync(client, template.Replace("{0}", "costPrice", StringComparison.Ordinal));
            var unknown = await GraphQLBodyAsync(client, template.Replace("{0}", "noSuchOne", StringComparison.Ordinal));
            unknown.Should().Contain("noSuchOne");
            hidden.Replace("costPrice", "noSuchOne", StringComparison.Ordinal).Should().Be(unknown);
        }

        var lambdas = new Func<Task>[]
        {
            () => InProcessAsync(shop, caller => caller.Query<Product>().Where(p => p.CostPrice > 1).ToListAsync(Ct)),
            () => InProcessAsync(shop, caller => caller.Query<Product>().OrderBy(p => p.CostPrice).ToListAsync(Ct)),
            () => InProcessAsync(shop, caller => caller.Query<Product>().Where(p => p.ReplacedBy!.CostPrice > 1).CountAsync(Ct)),
        };
        foreach (var lambda in lambdas)
        {
            (await lambda.Should().ThrowAsync<NotSupportedException>()).Which.Message.Should().EndWith(": Product.CostPrice is not part of the API.");
        }

        var changed = await InProcessAsync(shop, caller => caller.UpdateAsync<Product>(Hammer, c => c.Set(p => p.CostPrice, 1m), cancellationToken: Ct));
        changed.Problem!.Kind.Should().Be(ProblemKind.Invalid);
        (await CostPricesAsync(shop)).Should().Contain((Hammer, 6.4271m));
    }

    [Fact]
    public async Task Writes_keep_the_hidden_cost_price_and_return_none()
    {
        await using var shop = await ShopFactory.StartAsync();
        var client = shop.Client();

        using var patch = await SendAsync(client, HttpMethod.Patch, $"/odata/Products({Hammer})", """{"Price":11}""", representation: true);
        using var put = await SendAsync(
            client,
            HttpMethod.Put,
            "/odata/Products(2)",
            """{"Id":2,"Name":"Saw","Price":21,"Discontinued":true,"TenantId":1,"CategoryId":1}""",
            representation: true);
        using var post = await SendAsync(client, HttpMethod.Post, "/odata/Products", """{"Name":"Chisel","Price":7,"TenantId":1,"CategoryId":1}""", representation: true);
        using var action = await SendAsync(client, HttpMethod.Post, $"/odata/Products({Hammer})/Discontinue", """{"reason":"old"}""");
        var bodies = new List<string>();
        foreach (var response in new[] { patch, put, post, action })
        {
            var body = await response.Content.ReadAsStringAsync(Ct);
            response.IsSuccessStatusCode.Should().BeTrue(body);
            bodies.Add(body);
        }

        bodies.Add(await GraphQLBodyAsync(client, "mutation { updateProduct(input: { id: 2, price: 22 }) { product { id name price } } }"));
        var updated = await InProcessAsync(shop, caller => caller.UpdateAsync<Product>(2, c => c.Set(p => p.Price, 23.0), cancellationToken: Ct));
        var inserted = new Product { Name = "Plane", Price = 9, CostPrice = 1.2345m, TenantId = 1, CategoryId = 1 };
        var insert = await InProcessAsync(shop, caller => caller.InsertAsync(inserted, Ct));
        var discontinued = await InProcessAsync(shop, caller => caller.DiscontinueProductAsync(2, new DiscontinueArgs("old"), Ct));

        using (var chisel = JsonDocument.Parse(bodies[2]))
        {
            (await CostPricesAsync(shop)).Should().Contain((chisel.RootElement.GetProperty("Id").GetInt32(), null));
        }

        foreach (var body in bodies)
        {
            body.Should().Contain("rice").And.NotContainAny(["CostPrice", "costPrice"]).And.NotContainAny(CostPrices);
        }

        updated.Value.Item.Price.Should().Be(23.0);
        updated.Value.Item.CostPrice.Should().BeNull();
        insert.Value.Should().BeSameAs(inserted);
        inserted.Id.Should().BePositive();
        inserted.CostPrice.Should().BeNull();
        discontinued.Value!.Discontinued.Should().BeTrue();
        discontinued.Value.CostPrice.Should().BeNull();

        // The updates kept the stored cost prices, the PUT included; the inserts stored none, since no step sets one and
        // the in-process caller's value was reset before the steps ran.
        (await CostPricesAsync(shop)).Should().Contain([(Hammer, 6.4271m), (2, 13.5829m), (inserted.Id, null)]);
    }

    private static async Task ShouldAnswerAlikeAsync(HttpResponseMessage hidden, HttpResponseMessage unknown)
    {
        var unknownBody = await unknown.Content.ReadAsStringAsync(Ct);
        unknown.StatusCode.Should().Be(HttpStatusCode.BadRequest, unknownBody);
        unknownBody.Should().Contain(NoSuchOne);
        hidden.StatusCode.Should().Be(unknown.StatusCode);
        (await hidden.Content.ReadAsStringAsync(Ct)).Replace(CostPrice, NoSuchOne, StringComparison.Ordinal).Should().Be(unknownBody);
    }

    private static async Task<List<(int Id, decimal? CostPrice)>> CostPricesAsync(ShopFactory shop)
    {
        await using var scope = shop.Services.CreateAsyncScope();
        var products = await scope.ServiceProvider.GetRequiredService<ShopContext>().Products.AsNoTracking()
            .Select(p => new { p.Id, p.CostPrice }).ToListAsync(Ct);
        return [.. products.Select(p => (p.Id, p.CostPrice))];
    }

    private static async Task<string> GraphQLBodyAsync(HttpClient client, string query)
    {
        using var response = await client.PostAsJsonAsync(GraphQLClient.Path, new { query }, Ct);
        return await response.Content.ReadAsStringAsync(Ct);
    }

    private static string ODataLevel(JsonElement s)
        => $"{s.GetProperty("ProductId").GetInt32()} {s.GetProperty("Warehouse").GetString()} {s.GetProperty("Quantity").GetInt32()}";

    private static string StockLevelElement(string metadata)
    {
        var start = metadata.IndexOf("<EntityType Name=\"StockLevel\"", StringComparison.Ordinal);
        return metadata[start..metadata.IndexOf("</EntityType>", start, StringComparison.Ordinal)];
    }

    /// <summary>
    /// Runs one surface of a write on a fresh shop and reads the audit trail afterwards.
    /// </summary>
    private static async Task<IReadOnlyList<string>> OnFreshShopAsync(Func<ShopFactory, Task> run)
    {
        await using var shop = await ShopFactory.StartAsync();
        await run(shop);
        return await AuditAsync(shop);
    }

    private static async Task<IReadOnlyList<string>> AuditAsync(ShopFactory shop)
    {
        await using var scope = shop.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<ShopContext>().AuditEntries.AsNoTracking()
            .OrderBy(a => a.Id).ToListAsync(Ct);
        return [.. entries.Select(a => $"{a.ProductId} {a.Changed} {a.User}")];
    }

    private static async Task<IReadOnlyList<string>> StockAsync(ShopFactory shop)
    {
        await using var scope = shop.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ShopContext>().StockLevels.AsNoTracking()
            .OrderBy(s => s.ProductId).ThenBy(s => s.Warehouse)
            .Select(s => s.ProductId + " " + s.Warehouse + " " + s.Quantity)
            .ToListAsync(Ct);
    }

    private static async Task<List<string>> ServiceDocumentSetsAsync(HttpClient client)
    {
        using var json = JsonDocument.Parse(await client.GetStringAsync("/odata/", Ct));
        return [.. json.RootElement.GetProperty("value").EnumerateArray().Select(s => s.GetProperty("name").GetString()!).Order(StringComparer.Ordinal)];
    }

    private static async Task<JsonDocument> ODataJsonAsync(ShopFactory shop, string path)
    {
        using var response = await shop.Client().GetAsync(path, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return JsonDocument.Parse(body);
    }

    private static async Task<string?> ODataMessageAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return json.RootElement.GetProperty("error").GetProperty("message").GetString();
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, string body)
    {
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        return await client.PostAsync(path, content, Ct);
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path, string? body, bool representation = false)
    {
        using var request = new HttpRequestMessage(method, path)
        {
            Content = body is null ? null : new StringContent(body, Encoding.UTF8, "application/json"),
        };
        if (representation)
        {
            request.Headers.Add("Prefer", "return=representation");
        }

        return await client.SendAsync(request, Ct);
    }

    private static async Task<JsonElement> GraphQLTypeAsync(ShopFactory shop, string type)
    {
        var response = await shop.Client().QueryAsync($$"""{ __type(name: "{{type}}") { fields { name } } }""", cancellationToken: Ct);
        response.ErrorList.Should().BeEmpty();
        return response.Data.GetProperty("__type");
    }

    private static async Task<List<string>> GraphQLFieldNamesAsync(ShopFactory shop, string type)
        => [.. (await GraphQLTypeAsync(shop, type)).GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("name").GetString()!)];

    private static async Task<T> InProcessAsync<T>(ShopFactory shop, Func<ApiCaller<ShopContext>, Task<T>> call)
    {
        await using var scope = shop.Services.CreateAsyncScope();
        return await call(scope.ServiceProvider.GetRequiredService<IApi<ShopContext>>().For(Alice).For(new Tenant(1)));
    }
}
