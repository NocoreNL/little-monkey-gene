using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LittleMonkeyGene.GraphQL.Tests.Http;
using LittleMonkeyGene.Testing.Hosting;

namespace LittleMonkeyGene.GraphQL.Tests.Smoke;

/// <summary>
/// The GraphQL smoke list of the spec ("Trimming and AOT"), run against the sample shop seeded by
/// <see cref="Samples.Shop.ShopSeed"/> with 248 bulk products: in process (<see cref="InProcessSmokeTests"/>) and
/// against a published trimmed or Native AOT binary (<see cref="PublishedSmokeTests"/>).
/// </summary>
/// <remarks>
/// xUnit reads the skip conditions (<c>Reachable</c>, <c>DataScenarios</c>, <c>AotScenario</c>) from the test class
/// that runs, so every derived class hides the three static properties below with its own; these defaults only satisfy
/// the analyzer and skip everything. The scenarios only add to tenant 3, which none of them reads back except through
/// what it wrote, and add a supplier with a new <c>smoke-</c> code each run, which they archive again, so they can run
/// again against the same database, after the OData smoke tests or before them.
/// </remarks>
public abstract class SmokeScenarios
{
    private const string NotReachable = "The sample is not reachable: set GRAPHQL_SMOKE_URL to a running published sample.";
    private const string NoData = "Needs a reachable sample whose data queries work (not Native AOT, GRAPHQL_SMOKE_AOT=1).";
    private const string NotAot = "Only for a Native AOT binary (GRAPHQL_SMOKE_URL with GRAPHQL_SMOKE_AOT=1).";
    private const int TenantOneProducts = 250;

    /// <summary>
    /// Gets a value indicating whether the sample can be reached. Hidden by each derived class.
    /// </summary>
    public static bool Reachable => false;

    /// <summary>
    /// Gets a value indicating whether the data scenarios run: the sample is reachable and its data queries work.
    /// Hidden by each derived class.
    /// </summary>
    public static bool DataScenarios => false;

    /// <summary>
    /// Gets a value indicating whether the Native AOT scenario runs: the sample is reachable and its data queries do
    /// not work. Hidden by each derived class.
    /// </summary>
    public static bool AotScenario => false;

    /// <summary>
    /// Gets the client, without default headers; its base address is the sample's root.
    /// </summary>
    protected abstract HttpClient Client { get; }

    /// <summary>
    /// Gets a value indicating whether the sample can run EF queries. Native AOT cannot: EF refuses a query that was
    /// not precompiled, and the adapter's queries are composed at run time.
    /// </summary>
    protected abstract bool DataQueriesSupported { get; }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(SkipUnless = nameof(Reachable), Skip = NotReachable)]
    public async Task Introspection()
    {
        // The schema builds (under Native AOT too) and the sample keeps introspection on outside Development.
        var response = await QueryAsync(
            """
            {
              __schema { queryType { name } mutationType { name } }
              queryFields: __type(name: "Query") { fields { name } }
              status: __type(name: "ProductStatus") { enumValues { name } }
              product: __type(name: "Product") { fields { name } }
            }
            """);

        response.Status.Should().Be(HttpStatusCode.OK);
        response.ErrorList.Should().BeEmpty();
        var schema = response.Data.GetProperty("__schema");
        schema.GetProperty("queryType").GetProperty("name").GetString().Should().Be("Query");
        schema.GetProperty("mutationType").GetProperty("name").GetString().Should().Be("Mutation");

        // The sample's ConfigureApi hides the audit trail and makes stock levels nested-only: no root field for either.
        Names(response.Data.GetProperty("queryFields").GetProperty("fields")).Should().Contain(
            ["categories", "category", "products", "product", "suppliers", "supplier"])
            .And.NotContain(["stockLevels", "stockLevel", "auditEntries", "auditEntry"]);
        Names(response.Data.GetProperty("status").GetProperty("enumValues")).Should().Equal("ACTIVE", "RETIRED");

        // It hides Product.CostPrice too.
        Names(response.Data.GetProperty("product").GetProperty("fields")).Should().Contain("price").And.NotContain("costPrice");
    }

    [Fact(SkipUnless = nameof(AotScenario), Skip = NotAot)]
    public async Task Data_query_fails_under_native_aot()
    {
        DataQueriesSupported.Should().BeFalse();

        var response = await QueryAsync("{ products { nodes { name } } }");

        // EF refuses the runtime-composed query ("Query wasn't precompiled and dynamic code isn't supported with
        // NativeAOT."); the adapter logs it and answers INTERNAL without detail. The binary's console output, printed
        // by the CI job, carries EF's message.
        response.ErrorCodes.Should().Equal("INTERNAL");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be("The server could not process the request.");
        response.Data.GetProperty("products").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact(SkipUnless = nameof(DataScenarios), Skip = NoData)]
    public async Task Root_list_with_where_order_and_paging_to_the_end()
    {
        // Tenant 1's 248 bulk products cost 1 or 2 (the hammer 10, the saw 20): three pages, the 48 spares first.
        var sizes = new List<int>();
        var rows = new List<(int Id, double Price)>();
        string? after = null;
        do
        {
            var argument = after is null ? string.Empty : $"after: \"{after}\"";
            var response = await QueryAsync(
                $"{{ products(first: 100 where: {{ price: {{ lte: 2 }} }} order: [{{ price: DESC }}] {argument}) {{ nodes {{ id price }} pageInfo {{ hasNextPage endCursor }} }} }}");

            response.ErrorList.Should().BeEmpty();
            var products = response.Data.GetProperty("products");
            var page = products.GetProperty("nodes").EnumerateArray()
                .Select(n => (n.GetProperty("id").GetInt32(), n.GetProperty("price").GetDouble())).ToList();
            sizes.Add(page.Count);
            rows.AddRange(page);
            var pageInfo = products.GetProperty("pageInfo");
            after = pageInfo.GetProperty("hasNextPage").GetBoolean() ? pageInfo.GetProperty("endCursor").GetString() : null;
        }
        while (after is not null);

        sizes.Should().Equal(100, 100, 48);
        rows.Select(r => r.Id).Should().OnlyHaveUniqueItems();
        rows.Select(r => r.Price).Should().BeInDescendingOrder();
        rows.Take(48).Should().AllSatisfy(r => r.Price.Should().Be(2.0));
    }

    [Fact(SkipUnless = nameof(DataScenarios), Skip = NoData)]
    public async Task Lookup()
    {
        var response = await QueryAsync("{ found: product(id: 1) { name price status } otherTenant: product(id: 3) { name } }");

        response.ErrorList.Should().BeEmpty();
        var hammer = response.Data.GetProperty("found");
        hammer.GetProperty("name").GetString().Should().Be("Hammer");
        hammer.GetProperty("price").GetDouble().Should().Be(10.0);
        hammer.GetProperty("status").GetString().Should().Be("ACTIVE");
        response.Data.GetProperty("otherTenant").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact(SkipUnless = nameof(DataScenarios), Skip = NoData)]
    public async Task Hidden_cost_price()
    {
        // The sample's ConfigureApi hides Product.CostPrice: no field selects it, and an update returns none, under
        // trimming too, where the reset after the commit uses the compiled model.
        var name = $"Smoke{Guid.NewGuid():N}";
        var created = await QueryAsync(
            "mutation ($name: String!) { createProduct(input: { name: $name, price: 5, categoryId: 1 }) { id } }",
            new { name },
            tenant: "3");
        created.ErrorList.Should().BeEmpty();
        var id = created.Data.GetProperty("createProduct").GetProperty("id").GetInt32();
        var updated = await QueryAsync(
            "mutation ($id: Int!) { updateProduct(input: { id: $id, price: 6 }) { product { price } } }",
            new { id },
            tenant: "3");
        var hidden = await QueryAsync("{ product(id: 1) { costPrice } }");
        var unknown = await QueryAsync("{ product(id: 1) { noSuchOne } }");

        updated.ErrorList.Should().BeEmpty();
        updated.Data.GetProperty("updateProduct").GetProperty("product").GetProperty("price").GetDouble().Should().Be(6);
        unknown.ErrorList.Should().ContainSingle().Which.GetProperty("message").GetString().Should().Contain("noSuchOne");
        hidden.ErrorList.Should().ContainSingle().Which.GetProperty("message").GetString()
            .Should().Be(unknown.ErrorList[0].GetProperty("message").GetString()!.Replace("noSuchOne", "costPrice", StringComparison.Ordinal));
    }

    [Fact(SkipUnless = nameof(DataScenarios), Skip = NoData)]
    public async Task Nested_only_stock_levels_through_the_product()
    {
        // Stock levels are nested-only in the sample: read through their product, and no root field.
        var response = await QueryAsync("{ product(id: 1) { stockLevels { productId warehouse quantity } } }");
        var root = await QueryAsync("""{ stockLevel(productId: 1, warehouse: "North") { quantity } }""");

        response.ErrorList.Should().BeEmpty();
        response.Data.GetProperty("product").GetProperty("stockLevels").EnumerateArray()
            .Select(l => (l.GetProperty("warehouse").GetString(), l.GetProperty("quantity").GetInt32()))
            .Should().BeEquivalentTo([("North", 5), ("South", 0)]);
        root.ErrorList.Should().ContainSingle().Which.GetProperty("message").GetString().Should().Contain("stockLevel");
    }

    [Fact(SkipUnless = nameof(DataScenarios), Skip = NoData)]
    public async Task Two_level_nesting_with_a_filter_on_each_level()
    {
        // The tenant filter on a collection at level 2, under the tools, which hold tenant 2's drill too.
        var collection = await QueryAsync(
            """{ products(where: { name: { eq: "Hammer" } }) { nodes { name category { name products { name } } } } }""");

        // As tenant 2, a guarded reference at level 1 (the lantern's archived category) and at level 2 (the category
        // of the lantern's replacement), and the nested-only stock levels under each product, so never the stock of
        // a product tenant 2 cannot see.
        var references = await QueryAsync(
            "{ products(order: { id: ASC }) { nodes { name category { name } replacedBy { name category { name } } stockLevels { productId warehouse } } } }",
            tenant: "2");

        collection.ErrorList.Should().BeEmpty();
        var hammer = collection.Data.GetProperty("products").GetProperty("nodes")[0];
        hammer.GetProperty("category").GetProperty("name").GetString().Should().Be("Tools");
        Names(hammer.GetProperty("category").GetProperty("products")).Should().NotContain("Drill").And.Contain(["Hammer", "Saw"]);

        references.ErrorList.Should().BeEmpty();
        var products = references.Data.GetProperty("products").GetProperty("nodes").EnumerateArray()
            .ToDictionary(p => p.GetProperty("name").GetString()!);
        products.Keys.Should().Equal("Drill", "Lantern");
        products["Drill"].GetProperty("category").GetProperty("name").GetString().Should().Be("Tools");
        products["Drill"].GetProperty("replacedBy").ValueKind.Should().Be(JsonValueKind.Null, "the drill has no replacement");
        products["Lantern"].GetProperty("category").ValueKind.Should().Be(JsonValueKind.Null, "the archive is hidden");
        products["Lantern"].GetProperty("replacedBy").GetProperty("category").GetProperty("name").GetString().Should().Be("Tools");
        products.Values.SelectMany(p => p.GetProperty("stockLevels").EnumerateArray())
            .Select(l => (l.GetProperty("productId").GetInt32(), l.GetProperty("warehouse").GetString()))
            .Should().BeEquivalentTo([(3, "North"), (4, "South")], "only the stock of tenant 2's visible products");
    }

    [Fact(SkipUnless = nameof(DataScenarios), Skip = NoData)]
    public async Task Hidden_and_missing_optional_reference_read_as_null()
    {
        // Tenant 1: the hammer has no replacement, the saw's is tenant 2's drill. Tenant 2: the lantern's is the drill.
        const string Query = "{ products(where: { price: { gte: 10 } }) { nodes { name replacedBy { name } } } }";

        var tenantOne = await QueryAsync(Query);
        var tenantTwo = await QueryAsync(Query, tenant: "2");

        tenantOne.ErrorList.Should().BeEmpty();
        var one = ByName(tenantOne.Data, "replacedBy");
        one["Hammer"].ValueKind.Should().Be(JsonValueKind.Null, "the hammer has no replacement");
        one["Saw"].ValueKind.Should().Be(JsonValueKind.Null, "the saw's replacement is tenant 2's drill");

        tenantTwo.ErrorList.Should().BeEmpty();
        ByName(tenantTwo.Data, "replacedBy")["Lantern"].GetProperty("name").GetString().Should().Be("Drill");
    }

    [Fact(SkipUnless = nameof(DataScenarios), Skip = NoData)]
    public async Task Suppliers_read_from_the_view()
    {
        // SupplierSource starts every read of suppliers from the SupplierList view that --seed creates; the tenant and
        // archive filters apply on top of it. The other scenarios' smoke- suppliers come and go, so only they may be
        // listed besides the seeded two.
        var response = await QueryAsync("""{ suppliers(order: [{ code: ASC }]) { totalCount nodes { code } } supplier(code: "O'Brien") { name } }""");
        var otherTenant = await QueryAsync("{ suppliers { totalCount } }", tenant: "2");

        response.ErrorList.Should().BeEmpty();
        var suppliers = response.Data.GetProperty("suppliers");
        var codes = suppliers.GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("code").GetString()!).ToList();
        codes.Where(c => !c.StartsWith("smoke-", StringComparison.Ordinal)).Should().Equal("A/B", "O'Brien");
        suppliers.GetProperty("totalCount").GetInt32().Should().Be(codes.Count);
        response.Data.GetProperty("supplier").GetProperty("name").GetString().Should().Be("O'Brien and Sons");
        otherTenant.ErrorList.Should().BeEmpty();
        otherTenant.Data.GetProperty("suppliers").GetProperty("totalCount").GetInt32().Should().Be(0);
    }

    [Fact(SkipUnless = nameof(DataScenarios), Skip = NoData)]
    public async Task Total_count()
    {
        var response = await QueryAsync("{ products(first: 1) { totalCount nodes { id } } }");

        response.ErrorList.Should().BeEmpty();
        var products = response.Data.GetProperty("products");
        products.GetProperty("totalCount").GetInt32().Should().Be(TenantOneProducts);
        products.GetProperty("nodes").GetArrayLength().Should().Be(1);
    }

    [Fact(SkipUnless = nameof(DataScenarios), Skip = NoData)]
    public async Task Create_product_with_the_tenant_rule()
    {
        var name = $"Smoke{Guid.NewGuid():N}";

        var created = await QueryAsync(
            "mutation ($name: String!) { createProduct(input: { name: $name, price: 5, categoryId: 1 }) { id product { name tenantId category { name } } } }",
            new { name },
            tenant: "3");
        var otherTenant = await QueryAsync(
            "mutation ($name: String!) { createProduct(input: { name: $name, price: 5, categoryId: 1, tenantId: 1 }) { id } }",
            new { name = name + "x" },
            tenant: "3");

        created.ErrorList.Should().BeEmpty();
        var payload = created.Data.GetProperty("createProduct");
        var id = payload.GetProperty("id").GetInt32();
        var product = payload.GetProperty("product");
        product.GetProperty("name").GetString().Should().Be(name);
        product.GetProperty("tenantId").GetInt32().Should().Be(3);
        product.GetProperty("category").GetProperty("name").GetString().Should().Be("Tools");

        var ownRead = await QueryAsync("query ($id: Int!) { product(id: $id) { name } }", new { id }, tenant: "3");
        var foreignRead = await QueryAsync("query ($id: Int!) { product(id: $id) { name } }", new { id }, tenant: "1");
        ownRead.Data.GetProperty("product").GetProperty("name").GetString().Should().Be(name);
        foreignRead.ErrorList.Should().BeEmpty();
        foreignRead.Data.GetProperty("product").ValueKind.Should().Be(JsonValueKind.Null);

        otherTenant.ErrorCodes.Should().Equal("INVALID");
        otherTenant.ErrorList[0].GetProperty("message").GetString().Should().Be("A product can only be added to your own tenant.");
        otherTenant.Data.GetProperty("createProduct").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact(SkipUnless = nameof(DataScenarios), Skip = NoData)]
    public async Task Tenant_from_the_callback()
    {
        const string Query = "{ products { nodes { name } } }";

        var tenantTwo = await QueryAsync(Query, tenant: "2");
        var malformed = await QueryAsync(Query, tenant: "abc");
        var missing = await QueryAsync(Query, tenant: null);

        tenantTwo.ErrorList.Should().BeEmpty();
        Names(tenantTwo.Data.GetProperty("products").GetProperty("nodes")).Should().BeEquivalentTo("Drill", "Lantern");

        malformed.ErrorCodes.Should().Equal("INVALID_ARGUMENT");
        malformed.ErrorList[0].GetProperty("message").GetString().Should().Be("X-Tenant must be a positive number.");
        malformed.Data.GetProperty("products").ValueKind.Should().Be(JsonValueKind.Null);

        // The sample's tenant context is required: without the header the field fails closed, never rows of every tenant.
        missing.ErrorCodes.Should().Equal("INTERNAL");
        missing.Data.GetProperty("products").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact(SkipUnless = nameof(DataScenarios), Skip = NoData)]
    public async Task Update_and_delete_with_the_concurrency_token()
    {
        var code = $"smoke-{Guid.NewGuid():N}";
        const string Update =
            "mutation ($code: String!, $name: String!, $token: String) { updateSupplier(input: { code: $code, name: $name, concurrencyToken: $token }) { supplier { name concurrencyToken } } }";

        var created = await QueryAsync(
            "mutation ($code: String!) { createSupplier(input: { code: $code, name: \"Smoke Supplies\" }) { code } }", new { code });
        created.ErrorList.Should().BeEmpty();

        var read = await QueryAsync("query ($code: String!) { supplier(code: $code) { concurrencyToken } }", new { code });
        read.ErrorList.Should().BeEmpty();
        var token = read.Data.GetProperty("supplier").GetProperty("concurrencyToken").GetString();
        token.Should().NotBeNullOrEmpty();

        var updated = await QueryAsync(Update, new { code, name = "Renamed Supplies", token });
        var stale = await QueryAsync(Update, new { code, name = "Stale Supplies", token });

        updated.ErrorList.Should().BeEmpty();
        var supplier = updated.Data.GetProperty("updateSupplier").GetProperty("supplier");
        supplier.GetProperty("name").GetString().Should().Be("Renamed Supplies");
        var newToken = supplier.GetProperty("concurrencyToken").GetString();
        newToken.Should().NotBe(token);
        stale.ErrorCodes.Should().Equal("PRECONDITION_FAILED");
        stale.Data.GetProperty("updateSupplier").ValueKind.Should().Be(JsonValueKind.Null);

        var deleted = await QueryAsync(
            "mutation ($code: String!, $token: String) { deleteSupplier(input: { code: $code, concurrencyToken: $token }) { code } }",
            new { code, token = newToken });
        var gone = await QueryAsync("query ($code: String!) { supplier(code: $code) { code } }", new { code });

        deleted.ErrorList.Should().BeEmpty();
        deleted.Data.GetProperty("deleteSupplier").GetProperty("code").GetString().Should().Be(code);
        gone.ErrorList.Should().BeEmpty();
        gone.Data.GetProperty("supplier").ValueKind.Should().Be(JsonValueKind.Null);
    }

    private static List<string?> Names(JsonElement array)
        => [.. array.EnumerateArray().Select(e => e.GetProperty("name").GetString())];

    private static Dictionary<string, JsonElement> ByName(JsonElement data, string property)
        => data.GetProperty("products").GetProperty("nodes").EnumerateArray()
            .ToDictionary(p => p.GetProperty("name").GetString()!, p => p.GetProperty(property));

    private async Task<GraphQLResponse> QueryAsync(string query, object? variables = null, string? user = "alice", string? tenant = "1")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, GraphQLClient.Path)
        {
            Content = JsonContent.Create(new { query, variables }),
        };
        if (user is not null)
        {
            request.Headers.Add(Samples.Shop.HeaderAuthenticationHandler.UserHeader, user);
        }

        if (tenant is not null)
        {
            request.Headers.Add("X-Tenant", tenant);
        }

        using var response = await Client.SendAsync(request, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        return new GraphQLResponse(
            response.StatusCode,
            root.TryGetProperty("data", out var data) ? data.Clone() : default,
            root.TryGetProperty("errors", out var errors) ? errors.Clone() : default);
    }
}
