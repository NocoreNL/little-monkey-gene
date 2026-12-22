using System.Net;
using System.Security.Claims;
using System.Text.Json;
using LittleMonkeyGene.GraphQL.Tests.Http;
using LittleMonkeyGene.Samples.Shop;
using LittleMonkeyGene.Samples.Tenancy;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.GraphQL.Tests.Parity;

/// <summary>
/// One question asked of the sample's <c>Program</c> as tenant 1 through OData, GraphQL and the in-process API: all
/// three answer the same product ids in the same order, and that answer is what the hooks allow. The sample's data is
/// widened so that every case can go wrong: 25 more tenant 1 products, some above the price, in two categories and out
/// of name order; a tenant 1 lamp in the hidden archive category; and an anvil (tenant 2) and an axe (retired) that
/// would match every case if a filter did not hold.
/// </summary>
public sealed class ParityTests
{
    private const int LampId = 300;

    private static readonly ClaimsPrincipal Alice = new(new ClaimsIdentity([new Claim(ClaimTypes.Name, "alice")], "test"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Price_above_10_ordered_by_name_first_20()
    {
        await using var shop = await StartAsync();

        var expected = await ExpectedAsync(shop, q => q.Where(p => p.Price > 10).OrderBy(p => p.Name).Take(20));

        expected.Should().HaveCount(20, "22 of tenant 1's visible products cost more than 10");
        (await ODataIdsAsync(shop, "$filter=Price gt 10&$orderby=Name&$top=20")).Should().Equal(expected);
        (await GraphQLIdsAsync(shop, "where: { price: { gt: 10 } }, order: { name: ASC }, first: 20")).Should().Equal(expected);
        (await InProcessIdsAsync(shop, q => q.Where(p => p.Price > 10).OrderBy(p => p.Name).Take(20))).Should().Equal(expected);
    }

    [Fact]
    public async Task Category_named_Tools_through_the_navigation()
    {
        await using var shop = await StartAsync();

        var expected = await ExpectedAsync(shop, q => q.Where(p => p.Category.Name == "Tools").OrderBy(p => p.Id));

        expected.Should().HaveCount(18, "the hammer, the saw and 16 of the 25 parts are tenant 1's tools");
        (await ODataIdsAsync(shop, "$filter=Category/Name eq 'Tools'&$orderby=Id")).Should().Equal(expected);
        (await GraphQLIdsAsync(shop, """where: { category: { name: { eq: "Tools" } } }, order: { id: ASC }""")).Should().Equal(expected);
        (await InProcessIdsAsync(shop, q => q.Where(p => p.Category.Name == "Tools").OrderBy(p => p.Id))).Should().Equal(expected);
    }

    [Fact]
    public async Task Products_whose_category_is_hidden_match_no_filter_on_the_category()
    {
        await using var shop = await StartAsync();

        // The lamp is tenant 1's, visible and in the archive: only the category's own filter keeps it out.
        (await ExpectedAsync(shop, q => q.Where(p => p.Category.Name == ArchivedCategoryFilter.ArchiveName)))
            .Should().Equal([LampId], "without the category's filter the lamp would match");
        (await ODataIdsAsync(shop, "$filter=Category/Name eq 'Archive'&$orderby=Id")).Should().BeEmpty();
        (await GraphQLIdsAsync(shop, """where: { category: { name: { eq: "Archive" } } }, order: { id: ASC }""")).Should().BeEmpty();
        (await InProcessIdsAsync(shop, q => q.Where(p => p.Category.Name == ArchivedCategoryFilter.ArchiveName).OrderBy(p => p.Id)))
            .Should().BeEmpty();
    }

    [Fact]
    public async Task Product_whose_category_is_hidden_is_listed_without_its_category()
    {
        await using var shop = await StartAsync();

        // Every visible product, the lamp among them: the product is visible, only its category is not.
        var all = await ExpectedAsync(shop, q => q.OrderBy(p => p.Id));
        all.Should().Contain(LampId).And.HaveCount(28);
        (await ODataIdsAsync(shop, "$orderby=Id")).Should().Equal(all);
        (await GraphQLIdsAsync(shop, "order: { id: ASC }")).Should().Equal(all);
        (await InProcessIdsAsync(shop, q => q.OrderBy(p => p.Id))).Should().Equal(all);

        // Its category: null in GraphQL, 204 from the OData navigation, nothing in process.
        var graphQL = await shop.Client(tenant: "1").QueryAsync($"{{ product(id: {LampId}) {{ id category {{ name }} }} }}", cancellationToken: Ct);
        graphQL.ErrorList.Should().BeEmpty();
        graphQL.Data.GetProperty("product").GetProperty("id").GetInt32().Should().Be(LampId);
        graphQL.Data.GetProperty("product").GetProperty("category").ValueKind.Should().Be(JsonValueKind.Null);

        var odata = await shop.Client(tenant: "1").GetAsync($"/odata/Products({LampId})/Category", Ct);
        odata.StatusCode.Should().Be(HttpStatusCode.NoContent);

        await using var scope = shop.Services.CreateAsyncScope();
        var categories = await scope.ServiceProvider.GetRequiredService<IApi<ShopContext>>().For(Alice).For(new Tenant(1))
            .Query<Product>().Where(p => p.Id == LampId).Select(p => p.Category).ToListAsync(Ct);
        categories.IsSuccess.Should().BeTrue();
        categories.Value.Should().BeEmpty();
    }

    [Fact]
    public async Task Expand_and_nested_selection_return_the_same_rows()
    {
        await using var shop = await StartAsync();

        var odata = await shop.Client(tenant: "1").GetAsync("/odata/Categories?$expand=Products($select=Name)", Ct);
        var odataBody = await odata.Content.ReadAsStringAsync(Ct);
        odata.StatusCode.Should().Be(HttpStatusCode.OK, odataBody);
        var graphQL = await shop.Client(tenant: "1").QueryAsync("{ categories { nodes { id products { name } } } }", cancellationToken: Ct);
        graphQL.ErrorList.Should().BeEmpty();

        // Ordered in C#: GraphQL limits nested lists in SQL on the servers and loads them in full on SQLite, and neither
        // promises an order here. Tools has 18 products, within the nested page of 20, so nothing is cut short.
        using var json = JsonDocument.Parse(odataBody);
        var fromOData = json.RootElement.GetProperty("value").EnumerateArray()
            .OrderBy(c => c.GetProperty("Id").GetInt32())
            .Select(c => (Id: c.GetProperty("Id").GetInt32(), Names: Sorted(c.GetProperty("Products").EnumerateArray().Select(p => p.GetProperty("Name").GetString()))))
            .ToList();
        var fromGraphQL = graphQL.Data.GetProperty("categories").GetProperty("nodes").EnumerateArray()
            .OrderBy(c => c.GetProperty("id").GetInt32())
            .Select(c => (Id: c.GetProperty("id").GetInt32(), Names: Sorted(c.GetProperty("products").EnumerateArray().Select(p => p.GetProperty("name").GetString()))))
            .ToList();

        fromOData.Select(c => c.Id).Should().Equal(1, 2);
        fromOData.Single(c => c.Id == 1).Names.Should().HaveCount(18);
        fromGraphQL.Should().BeEquivalentTo(fromOData, o => o.WithStrictOrdering());
    }

    private static List<string?> Sorted(IEnumerable<string?> names) => [.. names.Order(StringComparer.Ordinal)];

    private static async Task<ShopFactory> StartAsync()
    {
        var shop = await ShopFactory.StartAsync();
        await using var scope = shop.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ShopContext>();
        for (var i = 0; i < 25; i++)
        {
            context.Products.Add(new Product
            {
                Id = 200 + i,
                Name = $"Part {(i * 7) % 25:D2}", // out of id order
                Price = 8 + ((i % 5) * 2.5), // 8, 10.5, 13, 15.5, 18: four in five above 10
                TenantId = 1,
                CategoryId = i % 3 == 0 ? 2 : 1, // garden or tools
            });
        }

        context.Products.AddRange(
            new Product { Id = LampId, Name = "Lamp", Price = 40, TenantId = 1, CategoryId = 3 },
            new Product { Id = 301, Name = "Anvil", Price = 50, TenantId = 2, CategoryId = 1 },
            new Product { Id = 302, Name = "Axe", Price = 60, TenantId = 1, CategoryId = 1, Status = ProductStatus.Retired });
        await context.SaveChangesAsync(Ct);
        return shop;
    }

    /// <summary>
    /// Answers the question straight from the database, with tenant 1's and the retired filter written out, and the
    /// category's filter left out: the oracle the three protocols are held to.
    /// </summary>
    private static async Task<IReadOnlyList<int>> ExpectedAsync(ShopFactory shop, Func<IQueryable<Product>, IQueryable<Product>> question)
    {
        await using var scope = shop.Services.CreateAsyncScope();
        var products = scope.ServiceProvider.GetRequiredService<ShopContext>().Products.AsNoTracking()
            .Where(p => p.TenantId == 1 && p.Status != ProductStatus.Retired);
        return await question(products).Select(p => p.Id).ToListAsync(Ct);
    }

    private static async Task<IReadOnlyList<int>> ODataIdsAsync(ShopFactory shop, string query)
    {
        var response = await shop.Client(tenant: "1").GetAsync("/odata/Products?" + query, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        using var json = JsonDocument.Parse(body);
        return [.. json.RootElement.GetProperty("value").EnumerateArray().Select(p => p.GetProperty("Id").GetInt32())];
    }

    private static async Task<IReadOnlyList<int>> GraphQLIdsAsync(ShopFactory shop, string arguments)
    {
        var response = await shop.Client(tenant: "1").QueryAsync($"{{ products({arguments}) {{ nodes {{ id }} }} }}", cancellationToken: Ct);
        response.ErrorList.Should().BeEmpty();
        return [.. response.Data.GetProperty("products").GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("id").GetInt32())];
    }

    private static async Task<IReadOnlyList<int>> InProcessIdsAsync(ShopFactory shop, Func<ApiQuery<Product>, ApiQuery<Product>> question)
    {
        await using var scope = shop.Services.CreateAsyncScope();
        var api = scope.ServiceProvider.GetRequiredService<IApi<ShopContext>>();
        var result = await question(api.For(Alice).For(new Tenant(1)).Query<Product>()).ToListAsync(Ct);
        result.IsSuccess.Should().BeTrue();
        return [.. result.Value.Select(p => p.Id)];
    }
}
