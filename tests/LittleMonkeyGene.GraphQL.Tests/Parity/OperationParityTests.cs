using System.Net;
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
/// The sample's operations asked of its <c>Program</c> as tenant 1 through OData, GraphQL and the typed in-process
/// methods: the same values, the same entities (compared by key and properties) and the same refusals. Functions are
/// asked of one database; each action surface runs on a fresh database of its own, so that their effects compare. The
/// sample's data is widened with tenant 1 products on both sides of the prices asked, an anvil (tenant 2) and an axe
/// (retired) that every answer would count if a filter did not hold. Path forms such as a function's result composed
/// with a navigation are OData's own and are not compared.
/// </summary>
public sealed class OperationParityTests
{
    private const int Tools = 1;
    private const int Archive = 3;
    private const int Hammer = 1;
    private const int Drill = 3;

    private static readonly ClaimsPrincipal Alice = new(new ClaimsIdentity([new Claim(ClaimTypes.Name, "alice")], "test"));
    private static readonly ClaimsPrincipal Anonymous = new(new ClaimsIdentity());

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PriceCount_alike()
    {
        await using var shop = await StartAsync();

        var expected = (await VisibleAsync(shop, q => q.Where(p => p.Price >= 15))).Count;
        expected.Should().Be(3, "the saw and two of the parts cost at least 15");

        var odata = await ODataJsonAsync(shop, "/odata/PriceCount(minPrice=15)");
        var graphQL = await GraphQLDataAsync(shop, "{ priceCount(minPrice: 15) }");
        var inProcess = await InProcessAsync(shop, caller => caller.PriceCountAsync(new PriceCountArgs(15), Ct));

        odata.GetProperty("value").GetInt32().Should().Be(expected);
        graphQL.GetProperty("priceCount").GetInt32().Should().Be(expected);
        inProcess.IsSuccess.Should().BeTrue();
        inProcess.Value.Should().Be(expected);
    }

    [Fact]
    public async Task CheapProducts_alike()
    {
        await using var shop = await StartAsync();

        var expected = await VisibleAsync(shop, q => q.Where(p => p.Price <= 15).OrderBy(p => p.Id));
        expected.Should().HaveCount(4, "the hammer and three of the parts cost at most 15");

        var odata = await ODataJsonAsync(shop, "/odata/CheapProducts(maxPrice=15)?$orderby=Id");
        var graphQL = await GraphQLDataAsync(shop, "{ cheapProducts(maxPrice: 15, order: { id: ASC }) { nodes { id name price discontinued categoryId } } }");
        var inProcess = await InProcessAsync(shop, caller => caller.CheapProducts(new CheapProductsArgs(15)).OrderBy(p => p.Id).ToListAsync(Ct));

        FromOData(odata.GetProperty("value")).Should().Equal(expected);
        FromGraphQL(graphQL.GetProperty("cheapProducts").GetProperty("nodes")).Should().Equal(expected);
        inProcess.IsSuccess.Should().BeTrue();
        inProcess.Value.Select(Row).Should().Equal(expected);
    }

    [Fact]
    public async Task CategorySummary_alike()
    {
        await using var shop = await StartAsync();

        var prices = (await VisibleAsync(shop, q => q.Where(p => p.CategoryId == Tools))).Select(r => r.Price).ToList();
        var expected = new CategoryStats(prices.Count, prices.Average());
        expected.Products.Should().Be(5, "the hammer, the saw and three of the parts are tenant 1's tools");

        var odata = await ODataJsonAsync(shop, $"/odata/Categories({Tools})/CategorySummary()");
        var graphQL = await GraphQLDataAsync(shop, $"{{ categorySummaryCategory(id: {Tools}) {{ products averagePrice }} }}");
        var inProcess = await InProcessAsync(shop, caller => caller.CategorySummaryCategoryAsync(Tools, Ct));

        ShouldMatch(new CategoryStats(odata.GetProperty("Products").GetInt32(), odata.GetProperty("AveragePrice").GetDouble()), expected);
        var stats = graphQL.GetProperty("categorySummaryCategory");
        ShouldMatch(new CategoryStats(stats.GetProperty("products").GetInt32(), stats.GetProperty("averagePrice").GetDouble()), expected);
        inProcess.IsSuccess.Should().BeTrue();
        ShouldMatch(inProcess.Value, expected);
    }

    [Fact]
    public async Task Discontinue_alike()
    {
        var odata = await OnFreshShopAsync(async shop =>
        {
            using var response = await PostAsync(shop.Client(), $"/odata/Products({Hammer})/Discontinue", """{"reason":"old"}""");
            var body = await response.Content.ReadAsStringAsync(Ct);
            response.StatusCode.Should().Be(HttpStatusCode.OK, body);
            using var json = JsonDocument.Parse(body);
            return ODataRow(json.RootElement);
        });
        var graphQL = await OnFreshShopAsync(async shop =>
        {
            var data = await GraphQLDataAsync(
                shop, $$"""mutation { discontinueProduct(input: { id: {{Hammer}}, reason: "old" }) { id name price discontinued categoryId } }""");
            return GraphQLRow(data.GetProperty("discontinueProduct"));
        });
        var inProcess = await OnFreshShopAsync(async shop =>
        {
            var result = await InProcessAsync(shop, caller => caller.DiscontinueProductAsync(Hammer, new DiscontinueArgs("old"), Ct));
            result.IsSuccess.Should().BeTrue();
            return Row(result.Value!);
        });

        odata.Answer.Should().Be(new ProductRow(Hammer, "Hammer", 10, true, Tools));
        graphQL.Answer.Should().Be(odata.Answer);
        inProcess.Answer.Should().Be(odata.Answer);
        odata.Products.Single(p => p.Id == Hammer).Discontinued.Should().BeTrue();
        graphQL.Products.Should().Equal(odata.Products);
        inProcess.Products.Should().Equal(odata.Products);
    }

    [Fact]
    public async Task ArchiveDiscontinued_alike()
    {
        var odata = await OnFreshShopAsync(async shop =>
        {
            using var response = await PostAsync(shop.Client(), "/odata/Products/ArchiveDiscontinued", null);
            var body = await response.Content.ReadAsStringAsync(Ct);
            response.StatusCode.Should().Be(HttpStatusCode.OK, body);
            using var json = JsonDocument.Parse(body);
            return json.RootElement.GetProperty("value").GetInt32();
        });
        var graphQL = await OnFreshShopAsync(async shop =>
            (await GraphQLDataAsync(shop, "mutation { archiveDiscontinuedProducts }")).GetProperty("archiveDiscontinuedProducts").GetInt32());
        var inProcess = await OnFreshShopAsync(async shop =>
        {
            var result = await InProcessAsync(shop, caller => caller.ArchiveDiscontinuedProductsAsync(cancellationToken: Ct));
            result.IsSuccess.Should().BeTrue();
            return result.Value;
        });

        // The saw and the two discontinued parts; the drill (tenant 2) and the axe (retired) are discontinued too.
        odata.Answer.Should().Be(3);
        graphQL.Answer.Should().Be(odata.Answer);
        inProcess.Answer.Should().Be(odata.Answer);
        odata.Products.Select(p => p.Id).Should().Contain([Drill, 302]).And.NotContain(2);
        graphQL.Products.Should().Equal(odata.Products);
        inProcess.Products.Should().Equal(odata.Products);
    }

    [Fact]
    public async Task RestockAll_alike()
    {
        var odata = await OnFreshShopAsync(async shop =>
        {
            using var response = await PostAsync(shop.Client(), "/odata/RestockAll", """{"quantity":2}""");
            response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
            return await StockAsync(shop);
        });
        var graphQL = await OnFreshShopAsync(async shop =>
        {
            (await GraphQLDataAsync(shop, "mutation { restockAll(input: { quantity: 2 }) }")).GetProperty("restockAll").GetBoolean().Should().BeTrue();
            return await StockAsync(shop);
        });
        var inProcess = await OnFreshShopAsync(async shop =>
        {
            var result = await InProcessAsync(shop, caller => caller.RestockAllAsync(new RestockArgs(2), Ct));
            result.IsSuccess.Should().BeTrue();
            return await StockAsync(shop);
        });

        // Only the stock levels of the hammer and the saw, the products tenant 1 sees.
        odata.Answer.Should().Equal("1 North 7", "1 South 2", "2 North 5", "3 North 2", "4 South 8", "50 South 4");
        graphQL.Answer.Should().Equal(odata.Answer);
        inProcess.Answer.Should().Equal(odata.Answer);
    }

    [Fact]
    public async Task Hidden_bound_target_alike()
    {
        await using var shop = await StartAsync();
        var before = await ProductsAsync(shop);

        // The archive category is hidden by its filter, the drill by the tenant filter.
        var summary = await RefusalsAsync(
            shop,
            client => client.GetAsync($"/odata/Categories({Archive})/CategorySummary()", Ct),
            $"{{ categorySummaryCategory(id: {Archive}) {{ products }} }}",
            "categorySummaryCategory",
            async caller => (await caller.CategorySummaryCategoryAsync(Archive, Ct)).Problem);
        var discontinue = await RefusalsAsync(
            shop,
            client => PostAsync(client, $"/odata/Products({Drill})/Discontinue", """{"reason":"old"}"""),
            $$"""mutation { discontinueProduct(input: { id: {{Drill}}, reason: "old" }) { id } }""",
            "discontinueProduct",
            async caller => (await caller.DiscontinueProductAsync(Drill, new DiscontinueArgs("old"), Ct)).Problem);

        foreach (var refusals in new[] { summary, discontinue })
        {
            refusals.Status.Should().Be(HttpStatusCode.NotFound);
            refusals.Code.Should().Be("NOT_FOUND");
            refusals.Problem.Kind.Should().Be(ProblemKind.NotFound);
            refusals.GraphQLMessage.Should().Be(refusals.Problem.Message);
            refusals.ODataMessage.Should().Be(refusals.Problem.Message);
        }

        (await ProductsAsync(shop)).Should().Equal(before);
    }

    [Fact]
    public async Task Denied_operation_alike()
    {
        await using var shop = await StartAsync();
        var before = await ProductsAsync(shop);

        var discontinue = await RefusalsAsync(
            shop,
            client => PostAsync(client, $"/odata/Products({Hammer})/Discontinue", """{"reason":"old"}"""),
            $$"""mutation { discontinueProduct(input: { id: {{Hammer}}, reason: "old" }) { id } }""",
            "discontinueProduct",
            async caller => (await caller.DiscontinueProductAsync(Hammer, new DiscontinueArgs("old"), Ct)).Problem,
            anonymous: true);
        var archive = await RefusalsAsync(
            shop,
            client => PostAsync(client, "/odata/Products/ArchiveDiscontinued", null),
            "mutation { archiveDiscontinuedProducts }",
            "archiveDiscontinuedProducts",
            async caller => (await caller.ArchiveDiscontinuedProductsAsync(cancellationToken: Ct)).Problem,
            anonymous: true);

        // The sample has a challenge scheme, so OData asks an anonymous caller to sign in.
        discontinue.Problem.Message.Should().Be("Sign in to discontinue products.");
        archive.Problem.Message.Should().Be("Sign in to archive products.");
        foreach (var refusals in new[] { discontinue, archive })
        {
            refusals.Status.Should().Be(HttpStatusCode.Unauthorized);
            refusals.Code.Should().Be("AUTH_NOT_AUTHENTICATED");
            refusals.Problem.Kind.Should().Be(ProblemKind.Forbidden);
            refusals.GraphQLMessage.Should().Be(refusals.Problem.Message);
        }

        (await ProductsAsync(shop)).Should().Equal(before);
    }

    private static ProductRow Row(Product p) => new(p.Id, p.Name, p.Price, p.Discontinued, p.CategoryId);

    private static ProductRow ODataRow(JsonElement p) => new(
        p.GetProperty("Id").GetInt32(),
        p.GetProperty("Name").GetString()!,
        p.GetProperty("Price").GetDouble(),
        p.GetProperty("Discontinued").GetBoolean(),
        p.GetProperty("CategoryId").GetInt32());

    private static ProductRow GraphQLRow(JsonElement p) => new(
        p.GetProperty("id").GetInt32(),
        p.GetProperty("name").GetString()!,
        p.GetProperty("price").GetDouble(),
        p.GetProperty("discontinued").GetBoolean(),
        p.GetProperty("categoryId").GetInt32());

    private static List<ProductRow> FromOData(JsonElement value) => [.. value.EnumerateArray().Select(ODataRow)];

    private static List<ProductRow> FromGraphQL(JsonElement nodes) => [.. nodes.EnumerateArray().Select(GraphQLRow)];

    // The average is computed by the database on one side and in memory on the other, so it may differ in its last bits.
    private static void ShouldMatch(CategoryStats actual, CategoryStats expected)
    {
        actual.Products.Should().Be(expected.Products);
        actual.AveragePrice.Should().BeApproximately(expected.AveragePrice, 1e-9);
    }

    /// <summary>
    /// Starts the sample with five more tenant 1 parts (8, 10.5, 13, 15.5 and 18; the first and the last
    /// discontinued; three tools and two garden ones), an anvil (tenant 2, 12) and an axe (retired, 14, discontinued).
    /// </summary>
    private static async Task<ShopFactory> StartAsync()
    {
        var shop = await ShopFactory.StartAsync();
        await using var scope = shop.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ShopContext>();
        for (var i = 0; i < 5; i++)
        {
            context.Products.Add(new Product
            {
                Id = 200 + i,
                Name = $"Part {i}",
                Price = 8 + (i * 2.5),
                Discontinued = i is 0 or 4,
                TenantId = 1,
                CategoryId = i % 2 == 0 ? Tools : 2,
            });
        }

        context.Products.AddRange(
            new Product { Id = 301, Name = "Anvil", Price = 12, TenantId = 2, CategoryId = Tools },
            new Product { Id = 302, Name = "Axe", Price = 14, Discontinued = true, TenantId = 1, CategoryId = Tools, Status = ProductStatus.Retired });
        await context.SaveChangesAsync(Ct);
        await context.Products.Where(p => p.Id == Drill).ExecuteUpdateAsync(u => u.SetProperty(p => p.Discontinued, true), Ct);
        return shop;
    }

    /// <summary>
    /// Runs one surface of an action on a fresh shop, and reads what it answered and every product afterwards.
    /// </summary>
    private static async Task<(T Answer, IReadOnlyList<ProductRow> Products)> OnFreshShopAsync<T>(Func<ShopFactory, Task<T>> run)
    {
        await using var shop = await StartAsync();
        var answer = await run(shop);
        return (answer, await ProductsAsync(shop));
    }

    /// <summary>
    /// The oracle: tenant 1's products that are not retired, straight from the database.
    /// </summary>
    private static async Task<IReadOnlyList<ProductRow>> VisibleAsync(ShopFactory shop, Func<IQueryable<Product>, IQueryable<Product>> question)
    {
        await using var scope = shop.Services.CreateAsyncScope();
        var products = scope.ServiceProvider.GetRequiredService<ShopContext>().Products.AsNoTracking()
            .Where(p => p.TenantId == 1 && p.Status != ProductStatus.Retired);
        return [.. (await question(products).ToListAsync(Ct)).Select(Row)];
    }

    private static async Task<IReadOnlyList<ProductRow>> ProductsAsync(ShopFactory shop)
    {
        await using var scope = shop.Services.CreateAsyncScope();
        var products = await scope.ServiceProvider.GetRequiredService<ShopContext>().Products.AsNoTracking().OrderBy(p => p.Id).ToListAsync(Ct);
        return [.. products.Select(Row)];
    }

    private static async Task<IReadOnlyList<string>> StockAsync(ShopFactory shop)
    {
        await using var scope = shop.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ShopContext>().StockLevels.AsNoTracking()
            .OrderBy(s => s.ProductId).ThenBy(s => s.Warehouse)
            .Select(s => s.ProductId + " " + s.Warehouse + " " + s.Quantity)
            .ToListAsync(Ct);
    }

    private static async Task<JsonElement> ODataJsonAsync(ShopFactory shop, string path)
    {
        using var response = await shop.Client().GetAsync(path, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        using var json = JsonDocument.Parse(body);
        return json.RootElement.Clone();
    }

    private static async Task<JsonElement> GraphQLDataAsync(ShopFactory shop, string query)
    {
        var response = await shop.Client().QueryAsync(query, cancellationToken: Ct);
        response.ErrorList.Should().BeEmpty();
        return response.Data;
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, string? body)
    {
        using var content = body is null ? null : new StringContent(body, Encoding.UTF8, "application/json");
        return await client.PostAsync(path, content, Ct);
    }

    private static async Task<T> InProcessAsync<T>(ShopFactory shop, Func<ApiCaller<ShopContext>, Task<T>> call, bool anonymous = false)
    {
        await using var scope = shop.Services.CreateAsyncScope();
        return await call(scope.ServiceProvider.GetRequiredService<IApi<ShopContext>>().For(anonymous ? Anonymous : Alice).For(new Tenant(1)));
    }

    /// <summary>
    /// Asks the same refused operation of the three surfaces, as alice or anonymously, and reads each refusal.
    /// </summary>
    private static async Task<Refusals> RefusalsAsync(
        ShopFactory shop,
        Func<HttpClient, Task<HttpResponseMessage>> odata,
        string graphQL,
        string field,
        Func<ApiCaller<ShopContext>, Task<Problem?>> inProcess,
        bool anonymous = false)
    {
        var user = anonymous ? null : "alice";
        using var response = await odata(shop.Client(user: user));
        var body = await response.Content.ReadAsStringAsync(Ct);
        string? odataMessage = null;
        if (body.Length > 0)
        {
            using var json = JsonDocument.Parse(body);
            odataMessage = json.RootElement.GetProperty("error").GetProperty("message").GetString();
        }

        var answer = await shop.Client(user: user).QueryAsync(graphQL, cancellationToken: Ct);
        answer.ErrorCodes.Should().ContainSingle();
        answer.Data.GetProperty(field).ValueKind.Should().Be(JsonValueKind.Null);
        var problem = await InProcessAsync(shop, inProcess, anonymous);
        problem.Should().NotBeNull();

        return new Refusals(
            response.StatusCode,
            odataMessage,
            answer.ErrorCodes[0],
            answer.ErrorList[0].GetProperty("message").GetString(),
            problem!);
    }

    private sealed record ProductRow(int Id, string Name, double Price, bool Discontinued, int CategoryId);

    private sealed record Refusals(HttpStatusCode Status, string? ODataMessage, string? Code, string? GraphQLMessage, Problem Problem);
}
