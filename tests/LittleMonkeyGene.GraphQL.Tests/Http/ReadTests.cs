using System.Linq.Expressions;
using System.Text.Json;
using LittleMonkeyGene.Samples.Shop;
using LittleMonkeyGene.Samples.Tenancy;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

public abstract class ReadTests : HostScenarios
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Tenant_1_sees_only_its_own_visible_products()
    {
        await using var shop = await StartShopAsync();

        var response = await shop.Client(tenant: "1").QueryAsync("{ products { nodes { id name } } }", cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();

        // Hammer and saw; the rake is tenant 1's but retired, the drill and the lantern are tenant 2's.
        Nodes(response.Data, "products").Select(n => (n.GetProperty("id").GetInt32(), n.GetProperty("name").GetString()))
            .Should().Equal((1, "Hammer"), (2, "Saw"));
    }

    [Fact]
    public async Task Scalars_of_every_kind_are_read()
    {
        await using var shop = await StartShopAsync();

        var response = await shop.Client(tenant: "1").QueryAsync(
            "{ product(id: 2) { id name price discontinued status tenantId categoryId replacedById } }",
            cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        var saw = response.Data.GetProperty("product");
        saw.GetProperty("name").GetString().Should().Be("Saw");
        saw.GetProperty("price").GetDouble().Should().Be(20.0);
        saw.GetProperty("discontinued").GetBoolean().Should().BeTrue();
        saw.GetProperty("status").GetString().Should().Be("ACTIVE");
        saw.GetProperty("tenantId").GetInt32().Should().Be(1);
        saw.GetProperty("categoryId").GetInt32().Should().Be(1);
        saw.GetProperty("replacedById").GetInt32().Should().Be(3);
    }

    [Fact]
    public async Task Lookup_finds_a_visible_product()
    {
        await using var shop = await StartShopAsync();

        var response = await shop.Client(tenant: "1").QueryAsync("{ product(id: 1) { name } }", cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        response.Data.GetProperty("product").GetProperty("name").GetString().Should().Be("Hammer");
    }

    [Theory]
    [InlineData(3)] // the drill, tenant 2's
    [InlineData(50)] // the rake, retired
    [InlineData(999)] // missing
    public async Task Lookup_of_a_hidden_or_missing_product_is_null_without_an_error(int id)
    {
        await using var shop = await StartShopAsync();

        var response = await shop.Client(tenant: "1").QueryAsync(
            "query ($id: Int!) { product(id: $id) { name } }",
            new { id },
            Ct);

        response.ErrorList.Should().BeEmpty();
        response.Data.GetProperty("product").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Composite_key_lookup_finds_a_stock_level()
    {
        // On the test host: the sample's stock levels are nested-only, so it has no stockLevel lookup.
        await using var shop = await StartHostAsync();

        var response = await shop.Client(tenant: "1").QueryAsync(
            """{ stockLevel(productId: 1, warehouse: "North") { productId warehouse quantity } }""",
            cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        var level = response.Data.GetProperty("stockLevel");
        level.GetProperty("productId").GetInt32().Should().Be(1);
        level.GetProperty("warehouse").GetString().Should().Be("North");
        level.GetProperty("quantity").GetInt32().Should().Be(5);
    }

    [Fact]
    public async Task Composite_key_lookup_of_a_row_hidden_by_a_filter_is_null_like_a_missing_one()
    {
        // Review Focus 5. The sample's stock levels belong to no tenant; this host hides the stock of products the
        // caller cannot see, so the drill's stock (tenant 2) exists but is hidden from tenant 1.
        await using var host = await StartHostAsync(
            stockLevels: s => s.Filter<StockOfVisibleProducts>(),
            services: s => s.AddScoped<StockOfVisibleProducts>());
        var client = host.Client(tenant: "1");

        var hidden = await client.QueryAsync("""{ stockLevel(productId: 3, warehouse: "North") { quantity } }""", cancellationToken: Ct);
        var missing = await client.QueryAsync("""{ stockLevel(productId: 3, warehouse: "West") { quantity } }""", cancellationToken: Ct);
        var visible = await client.QueryAsync("""{ stockLevel(productId: 1, warehouse: "North") { quantity } }""", cancellationToken: Ct);

        hidden.ErrorList.Should().BeEmpty();
        hidden.Data.GetProperty("stockLevel").ValueKind.Should().Be(JsonValueKind.Null);
        missing.ErrorList.Should().BeEmpty();
        missing.Data.GetProperty("stockLevel").ValueKind.Should().Be(JsonValueKind.Null);
        visible.Data.GetProperty("stockLevel").GetProperty("quantity").GetInt32().Should().Be(5, "the filter hides only other tenants' stock");
    }

    [Fact]
    public async Task Anonymous_request_fails_products_with_AUTH_NOT_AUTHENTICATED_and_answers_categories()
    {
        await using var shop = await StartShopAsync();

        var response = await shop.Client(user: null, tenant: "1").QueryAsync(
            "{ products { nodes { name } } categories { nodes { name } } }",
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("AUTH_NOT_AUTHENTICATED");
        var error = response.ErrorList[0];
        error.GetProperty("message").GetString().Should().Be("Sign in to work with products.");
        error.GetProperty("path").EnumerateArray().Select(p => p.GetString()).Should().Equal("products");
        response.Data.GetProperty("products").ValueKind.Should().Be(JsonValueKind.Null);
        Nodes(response.Data, "categories").Select(n => n.GetProperty("name").GetString()).Should().Equal("Tools", "Garden");
    }

    [Fact]
    public async Task Authenticated_user_denied_by_an_authorizer_gets_AUTH_NOT_AUTHORIZED()
    {
        await using var host = await StartHostAsync(
            categories: c => c.Authorize<DenyAll>(),
            services: s => s.AddScoped<DenyAll>());

        var response = await host.Client().QueryAsync("{ categories { nodes { name } } }", cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("AUTH_NOT_AUTHORIZED");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be("Denied by the test.");
        response.Data.GetProperty("categories").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Request_without_a_tenant_fails_every_adapter_field_with_INTERNAL_and_no_rows()
    {
        // Review Focus 4, as ruled: the sample's TenantContext is required, so a request without X-Tenant is a server
        // fault (OData answers 500), never rows of every tenant nor of none.
        await using var shop = await StartShopAsync();

        var response = await shop.Client(tenant: null).QueryAsync(
            "{ products { nodes { name } } suppliers { nodes { name } } product(id: 1) { name } }",
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INTERNAL", "INTERNAL", "INTERNAL");
        response.ErrorList.Select(e => e.GetProperty("message").GetString()).Should().AllBe("The server could not process the request.");
        response.ErrorList.Select(e => string.Join('/', Path(e))).Should().BeEquivalentTo("products", "suppliers", "product");
        response.Data.GetProperty("products").ValueKind.Should().Be(JsonValueKind.Null);
        response.Data.GetProperty("suppliers").ValueKind.Should().Be(JsonValueKind.Null);
        response.Data.GetProperty("product").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Theory]
    [InlineData("{ product(id: 1) { name } }", "product", false)]
    [InlineData("""{ stockLevel(productId: 1, warehouse: "North") { quantity } }""", "stockLevel", true)]
    public async Task Malformed_tenant_header_fails_lookups_with_INVALID_ARGUMENT(string query, string field, bool onTestHost)
    {
        // The stock-level lookup on the test host, which maps the sample's X-Tenant callback: the sample's stock levels
        // are nested-only, so it has no such lookup.
        await using IAsyncDisposable host = onTestHost ? await StartHostAsync() : await StartShopAsync();
        var client = host is GraphQLTestHost test ? test.Client(tenant: "abc") : ((ShopFactory)host).Client(tenant: "abc");

        var response = await client.QueryAsync(query, cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID_ARGUMENT");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be("X-Tenant must be a positive number.");
        Path(response.ErrorList[0]).Should().Equal(field);
        response.Data.GetProperty(field).ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Missing_required_caller_value_on_a_host_without_callback_is_INTERNAL_without_detail()
    {
        await using var host = await StartHostAsync(tenantCallback: false);

        var response = await host.Client(tenant: "1").QueryAsync("{ products { nodes { name } } }", cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INTERNAL");
        var message = response.ErrorList[0].GetProperty("message").GetString();
        message.Should().Be("The server could not process the request.");
        Path(response.ErrorList[0]).Should().Equal("products");
        response.ErrorList[0].GetProperty("extensions").EnumerateObject().Select(p => p.Name).Should().Equal("code");
    }

    [Fact]
    public async Task Request_without_request_state_is_a_logged_INTERNAL_error()
    {
        // A host interceptor replaces the adapter's, as a WebSocket request would bypass it: the request has no state.
        await using var host = await StartHostAsync(
            schema: s => s.AddHttpRequestInterceptor<HotChocolate.AspNetCore.DefaultHttpRequestInterceptor>());

        var response = await host.Client().QueryAsync("{ products { nodes { name } } }", cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INTERNAL");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be("The server could not process the request.");
        response.Data.GetProperty("products").ValueKind.Should().Be(JsonValueKind.Null);
        host.Logs.Entries.Should().ContainSingle(e => e.Category == "LittleMonkeyGene.GraphQL" && e.Level == Microsoft.Extensions.Logging.LogLevel.Error)
            .Which.Exception.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Contain("interceptor");
    }

    [Fact]
    public async Task First_caps_the_page_and_reports_a_next_page()
    {
        await using var shop = await StartShopAsync(bulkProducts: 10);
        var client = shop.Client(tenant: "1");

        var page = await client.QueryAsync("{ products(first: 3) { nodes { id } pageInfo { hasNextPage hasPreviousPage } } }", cancellationToken: Ct);
        var all = await client.QueryAsync("{ products(first: 50) { nodes { id } pageInfo { hasNextPage } } }", cancellationToken: Ct);
        var none = await client.QueryAsync("{ products(first: 0) { nodes { id } pageInfo { hasNextPage } } }", cancellationToken: Ct);

        page.ErrorList.Should().BeEmpty();
        Nodes(page.Data, "products").Select(n => n.GetProperty("id").GetInt32()).Should().Equal(1, 2, 101);
        page.Data.GetProperty("products").GetProperty("pageInfo").GetProperty("hasNextPage").GetBoolean().Should().BeTrue();
        page.Data.GetProperty("products").GetProperty("pageInfo").GetProperty("hasPreviousPage").GetBoolean().Should().BeFalse();
        Nodes(all.Data, "products").Should().HaveCount(12);
        all.Data.GetProperty("products").GetProperty("pageInfo").GetProperty("hasNextPage").GetBoolean().Should().BeFalse();
        Nodes(none.Data, "products").Should().BeEmpty();
        none.Data.GetProperty("products").GetProperty("pageInfo").GetProperty("hasNextPage").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task First_above_the_page_size_gets_the_page_size()
    {
        await using var host = await StartHostAsync(options: o => o.PageSize = 2);

        var response = await host.Client().QueryAsync("{ stockLevels(first: 100) { nodes { warehouse } } }", cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        Nodes(response.Data, "stockLevels").Should().HaveCount(2);
    }

    [Fact]
    public async Task Negative_first_is_INVALID_ARGUMENT()
    {
        await using var shop = await StartShopAsync();

        var response = await shop.Client().QueryAsync("{ products(first: -1) { nodes { id } } }", cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID_ARGUMENT");
        response.ErrorList[0].GetProperty("message").GetString().Should().Contain("first");
    }

    [Fact]
    public async Task Edges_give_the_same_nodes_as_nodes()
    {
        await using var shop = await StartShopAsync();

        var response = await shop.Client().QueryAsync(
            "{ products { edges { node { name } } nodes { id } } }",
            cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        response.Data.GetProperty("products").GetProperty("edges").EnumerateArray()
            .Select(e => e.GetProperty("node").GetProperty("name").GetString()).Should().Equal("Hammer", "Saw");
        Nodes(response.Data, "products").Select(n => n.GetProperty("id").GetInt32()).Should().Equal(1, 2);
    }

    internal static IReadOnlyList<string?> Path(JsonElement error)
        => error.TryGetProperty("path", out var path) ? [.. path.EnumerateArray().Select(p => p.GetString())] : [];

    internal static IReadOnlyList<JsonElement> Nodes(JsonElement data, string field)
        => [.. data.GetProperty(field).GetProperty("nodes").EnumerateArray()];

    /// <summary>
    /// Hides the stock of products the caller cannot see.
    /// </summary>
    /// <param name="tenant">The scope's tenant.</param>
    public sealed class StockOfVisibleProducts(CurrentTenant tenant) : IFilter<StockLevel>
    {
        public Expression<Func<StockLevel, bool>> Filter(ReadContext context) => s => s.Product.TenantId == tenant.Id;
    }

    /// <summary>
    /// Denies every read.
    /// </summary>
    public sealed class DenyAll : IAuthorize<Category>
    {
        public ValueTask<HookResult> Authorize(AuthorizeContext context)
            => HookResult.Reject(ProblemKind.Forbidden, "Denied by the test.");
    }
}

/// <summary>
/// <see cref="ReadTests"/> on the Microsoft container, with the plain context registration.
/// </summary>
public sealed class MicrosoftReadTests : ReadTests
{
    protected override TestContainer Container => TestContainer.Microsoft;
}
