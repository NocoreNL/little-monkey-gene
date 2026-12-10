using System.Net;
using System.Text;
using System.Text.Json;

namespace LittleMonkeyGene.OData.Tests.Smoke;

/// <summary>
/// The smoke list of the spec ("Trimming and AOT"), run against the sample shop seeded by
/// <see cref="Samples.Shop.ShopSeed"/> with 248 bulk products: in process (<see cref="InProcessSmokeTests"/>) and
/// against a published trimmed or Native AOT binary (<see cref="PublishedSmokeTests"/>).
/// </summary>
/// <remarks>
/// xUnit reads the skip conditions (<c>Reachable</c>, <c>DataScenarios</c>, <c>AotScenario</c>) from the test class
/// that runs, so every derived class hides the three static properties below with its own; these defaults only satisfy
/// the analyzer and skip everything. The scenarios only add to tenant 3, which none of them reads back except through
/// what it wrote, and add suppliers with a new <c>smoke-</c> code each run, which they archive again, so they can run
/// again against the same database.
/// </remarks>
public abstract class SmokeScenarios
{
    private const string NotReachable = "The sample is not reachable: set ODATA_SMOKE_URL to a running published sample.";
    private const string NoData = "Needs a reachable sample whose data queries work (not Native AOT, ODATA_SMOKE_AOT=1).";
    private const string NotAot = "Only for a Native AOT binary (ODATA_SMOKE_URL with ODATA_SMOKE_AOT=1).";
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
    public async Task Service_document()
    {
        using var response = await GetAsync("/odata");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        json.RootElement.GetProperty("value").EnumerateArray().Select(e => e.GetProperty("name").GetString())
            .Should().BeEquivalentTo("Categories", "Products", "Suppliers"); // stock levels are nested-only, the audit trail hidden
    }

    [Fact(SkipUnless = nameof(Reachable), Skip = NotReachable)]
    public async Task Metadata()
    {
        using var response = await GetAsync("/odata/$metadata");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/xml");
        var csdl = await response.Content.ReadAsStringAsync(Ct);
        csdl.Should().Contain("<EntitySet Name=\"Products\"").And.Contain("<EnumType Name=\"ProductStatus\"")
            .And.Contain("<PropertyRef Name=\"Warehouse\"")
            .And.Contain("<Function Name=\"PriceCount\"").And.Contain("<Action Name=\"Discontinue\"")
            .And.Contain("Org.OData.Core.V1.DefaultNamespace")
            .And.NotContain("CostPrice"); // hidden by the sample's ConfigureApi
    }

    [Fact(SkipUnless = nameof(Reachable), Skip = NotReachable)]
    public async Task OpenApi_document()
    {
        // The converter, the post-processing and the sample's hook run under trimming and Native AOT too; the document
        // reads no data, so no caller values are sent.
        using var response = await GetAsync("/odata/$openapi", user: null, tenant: null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
        using var json = await Json(response);
        json.RootElement.GetProperty("openapi").GetString().Should().StartWith("3.1.");
        json.RootElement.GetProperty("info").GetProperty("title").GetString().Should().Be("Shop sample");
        json.RootElement.GetProperty("servers")[0].GetProperty("url").GetString().Should().Be("./");
        json.RootElement.GetProperty("paths").EnumerateObject().Select(p => p.Name)
            .Should().Contain("/PriceCount(minPrice={minPrice})");
        json.RootElement.GetRawText().Should().NotContain("CostPrice"); // hidden by the sample's ConfigureApi
    }

    [Fact(SkipUnless = nameof(AotScenario), Skip = NotAot)]
    public async Task Data_query_fails_under_native_aot()
    {
        DataQueriesSupported.Should().BeFalse();

        using var response = await GetAsync("/odata/Products");

        // EF refuses the runtime-composed query ("Query wasn't precompiled and dynamic code isn't supported with
        // NativeAOT."); the binary's console output, printed by the CI job, carries the message.
        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        (await response.Content.ReadAsStringAsync(Ct)).Should().NotContain("Hammer");
    }

    [Fact(SkipUnless = nameof(DataScenarios), Skip = NoData)]
    public async Task Entity_set()
    {
        using var response = await GetAsync("/odata/Categories", user: null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        Names(json).Should().BeEquivalentTo("Tools", "Garden");
    }

    [Fact(SkipUnless = nameof(DataScenarios), Skip = NoData)]
    public async Task Key()
    {
        using var found = await GetAsync("/odata/Products(1)");
        using var otherTenant = await GetAsync("/odata/Products(3)");
        using var quoted = await GetAsync("/odata/Suppliers('O''Brien')");

        found.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var json = await Json(found))
        {
            json.RootElement.GetProperty("Name").GetString().Should().Be("Hammer");
            json.RootElement.GetProperty("Price").GetDouble().Should().Be(10.0);
            json.RootElement.GetProperty("Status").GetString().Should().Be("Active");
        }

        otherTenant.StatusCode.Should().Be(HttpStatusCode.NotFound);
        quoted.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact(SkipUnless = nameof(DataScenarios), Skip = NoData)]
    public async Task Suppliers_read_from_the_view()
    {
        // SupplierSource starts every read of suppliers from the SupplierList view that --seed creates; the tenant and
        // archive filters apply on top of it. The other scenarios' smoke- suppliers come and go, so they are left out.
        using var list = await GetAsync("/odata/Suppliers?$filter=not startswith(Code,'smoke-')&$orderby=Code&$count=true");
        using var otherTenant = await GetAsync("/odata/Suppliers/$count", tenant: "2");

        list.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var json = await Json(list))
        {
            Names(json).Should().Equal("Slash Supplies", "O'Brien and Sons");
            json.RootElement.GetProperty("@odata.count").GetInt32().Should().Be(2);
        }

        otherTenant.StatusCode.Should().Be(HttpStatusCode.OK);
        (await otherTenant.Content.ReadAsStringAsync(Ct)).Should().Be("0");
    }

    [Fact(SkipUnless = nameof(DataScenarios), Skip = NoData)]
    public async Task Composite_key()
    {
        // Stock levels are nested-only in the sample: addressed through their product, never at the top level.
        using var response = await GetAsync("/odata/Products(1)/StockLevels(ProductId=1,Warehouse='North')");
        using var topLevel = await GetAsync("/odata/StockLevels(ProductId=1,Warehouse='North')");

        topLevel.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        json.RootElement.GetProperty("Quantity").GetInt32().Should().Be(5);
    }

    [Fact(SkipUnless = nameof(DataScenarios), Skip = NoData)]
    public async Task Navigation()
    {
        using var collection = await GetAsync("/odata/Categories(1)/Products?$filter=Price gt 5");
        using var reference = await GetAsync("/odata/Products(1)/Category");
        using var missingParent = await GetAsync("/odata/Categories(99)/Products");
        using var hiddenTarget = await GetAsync("/odata/Products(4)/Category", tenant: "2");

        collection.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var json = await Json(collection))
        {
            Names(json).Should().BeEquivalentTo("Hammer", "Saw");
        }

        reference.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var json = await Json(reference))
        {
            json.RootElement.GetProperty("Name").GetString().Should().Be("Tools");
        }

        missingParent.StatusCode.Should().Be(HttpStatusCode.NotFound);
        hiddenTarget.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact(SkipUnless = nameof(DataScenarios), Skip = NoData)]
    public async Task Expand_with_nested_options()
    {
        using var response = await GetAsync("/odata/Categories?$expand=Products($top=2;$count=true)");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        var categories = json.RootElement.GetProperty("value").EnumerateArray().ToDictionary(c => c.GetProperty("Name").GetString()!);
        categories.Keys.Should().BeEquivalentTo("Tools", "Garden");

        // Tools holds all 250 products of tenant 1; $top=2 writes two of them, counts all of them and ends the paging.
        var tools = categories["Tools"];
        tools.GetProperty("Products").GetArrayLength().Should().Be(2);
        tools.GetProperty("Products@odata.count").GetInt32().Should().Be(TenantOneProducts);
        tools.TryGetProperty("Products@odata.nextLink", out _).Should().BeFalse();

        // The retired rake is hidden from the garden.
        categories["Garden"].GetProperty("Products").GetArrayLength().Should().Be(0);
        categories["Garden"].GetProperty("Products@odata.count").GetInt32().Should().Be(0);
    }

    [Theory(SkipUnless = nameof(DataScenarios), Skip = NoData)]
    [InlineData("/odata/Products", "contains(Name,'amm')", new[] { "Hammer" })]
    [InlineData("/odata/Products", "Category/Name eq 'Tools' and Price gt 5", new[] { "Hammer", "Saw" })]
    [InlineData("/odata/Categories", "Products/any(p: p/Name eq 'Hammer')", new[] { "Tools" })]
    [InlineData("/odata/Categories", "Products/any(p: p/Name eq 'Drill')", new string[0])]
    public async Task Filter(string set, string filter, string[] expected)
    {
        using var response = await GetAsync(set + "?$filter=" + Uri.EscapeDataString(filter));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        Names(json).Should().BeEquivalentTo(expected);
    }

    [Theory(SkipUnless = nameof(DataScenarios), Skip = NoData)]
    [InlineData("Id desc", new[] { "Saw", "Hammer" })]
    [InlineData("Price desc", new[] { "Saw", "Hammer" })]
    [InlineData("Name", new[] { "Hammer", "Saw" })]
    public async Task Orderby_int_double_string(string orderby, string[] expected)
    {
        using var response = await GetAsync("/odata/Products?$filter=Price gt 5&$orderby=" + Uri.EscapeDataString(orderby));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        Names(json).Should().Equal(expected);
    }

    [Fact(SkipUnless = nameof(DataScenarios), Skip = NoData)]
    public async Task Paging_to_the_end()
    {
        var sizes = new List<int>();
        var names = new List<string?>();
        string? url = "/odata/Products";
        while (url is not null)
        {
            using var response = await GetAsync(url);
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            using var json = await Json(response);
            var page = Names(json);
            sizes.Add(page.Count);
            names.AddRange(page);
            url = json.RootElement.TryGetProperty("@odata.nextLink", out var next) ? next.GetString() : null;
        }

        sizes.Should().Equal(100, 100, 50);
        names.Should().OnlyHaveUniqueItems().And.HaveCount(TenantOneProducts);
    }

    [Fact(SkipUnless = nameof(DataScenarios), Skip = NoData)]
    public async Task Count()
    {
        using var segment = await GetAsync("/odata/Products/$count");
        using var option = await GetAsync("/odata/Products?$count=true&$top=1");

        segment.StatusCode.Should().Be(HttpStatusCode.OK);
        (await segment.Content.ReadAsStringAsync(Ct)).Should().Be(TenantOneProducts.ToString(System.Globalization.CultureInfo.InvariantCulture));
        option.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(option);
        json.RootElement.GetProperty("@odata.count").GetInt32().Should().Be(TenantOneProducts);
        json.RootElement.GetProperty("value").GetArrayLength().Should().Be(1);
    }

    [Fact(SkipUnless = nameof(DataScenarios), Skip = NoData)]
    public async Task Select()
    {
        using var response = await GetAsync("/odata/Products?$filter=Price gt 5&$select=Name");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        var items = json.RootElement.GetProperty("value").EnumerateArray().ToList();
        items.Should().HaveCount(2);
        items.Should().AllSatisfy(item => item.EnumerateObject().Select(p => p.Name).Where(n => !n.StartsWith('@'))
            .Should().BeEquivalentTo("Id", "Name"));
    }

    [Fact(SkipUnless = nameof(DataScenarios), Skip = NoData)]
    public async Task Post_with_the_tenant_rule()
    {
        var name = $"Smoke{Guid.NewGuid():N}";

        using var created = await PostAsync("/odata/Products", $$"""{"Name":"{{name}}","Price":5,"CategoryId":1}""", tenant: "3");
        using var otherTenant = await PostAsync("/odata/Products", $$"""{"Name":"{{name}}x","Price":5,"CategoryId":1,"TenantId":1}""", tenant: "3");

        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var location = created.Headers.Location!.ToString();
        using (var json = await Json(created))
        {
            json.RootElement.GetProperty("Name").GetString().Should().Be(name);
            json.RootElement.GetProperty("TenantId").GetInt32().Should().Be(3);
        }

        using var ownRead = await GetAsync(location, tenant: "3");
        using var foreignRead = await GetAsync(location, tenant: "1");
        ownRead.StatusCode.Should().Be(HttpStatusCode.OK);
        foreignRead.StatusCode.Should().Be(HttpStatusCode.NotFound);

        otherTenant.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await otherTenant.Content.ReadAsStringAsync(Ct)).Should().Contain("A product can only be added to your own tenant.");
    }

    [Fact(SkipUnless = nameof(DataScenarios), Skip = NoData)]
    public async Task Tenant_filter_through_the_callback()
    {
        using var tenantTwo = await GetAsync("/odata/Products", tenant: "2");
        using var malformed = await GetAsync("/odata/Products", tenant: "abc");

        tenantTwo.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var json = await Json(tenantTwo))
        {
            Names(json).Should().BeEquivalentTo("Drill", "Lantern");
        }

        malformed.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact(SkipUnless = nameof(DataScenarios), Skip = NoData)]
    public async Task Patch_and_delete_with_etags()
    {
        var code = $"smoke-{Guid.NewGuid():N}";
        var url = $"/odata/Suppliers('{code}')";

        using var created = await PostAsync("/odata/Suppliers", $$"""{"Code":"{{code}}","Name":"Smoke Supplies"}""");
        created.StatusCode.Should().Be(HttpStatusCode.Created);

        using var read = await GetAsync(url);
        read.StatusCode.Should().Be(HttpStatusCode.OK);
        var etag = read.Headers.ETag!.ToString();

        // The body of the read goes back as it is, with its key, its read-only Archived and its control annotations,
        // which OData 4.01 has the service ignore; If-Match is the check.
        var body = System.Text.Json.Nodes.JsonNode.Parse(await read.Content.ReadAsStringAsync(Ct))!.AsObject();
        body["Name"] = "Renamed Supplies";
        body["Archived"] = true;
        using var patched = await PatchAsync(url, body.ToJsonString(), etag);
        using var stale = await PatchAsync(url, """{"Name":"Stale Supplies"}""", etag);
        patched.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var newEtag = patched.Headers.ETag!.ToString();
        newEtag.Should().NotBe(etag);
        stale.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);

        // Archived was ignored: the filter that hides archived suppliers still shows this one.
        using var renamed = await GetAsync(url);
        renamed.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var json = await JsonDocument.ParseAsync(await renamed.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct))
        {
            json.RootElement.GetProperty("Name").GetString().Should().Be("Renamed Supplies");
            json.RootElement.GetProperty("Archived").GetBoolean().Should().BeFalse();
        }

        using var deleted = await DeleteAsync(url, newEtag);
        using var gone = await GetAsync(url);
        deleted.StatusCode.Should().Be(HttpStatusCode.NoContent);
        gone.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await gone.Content.ReadAsStringAsync(Ct)).Should().Contain($"There is no Suppliers with key {code}.");
    }

    [Fact(SkipUnless = nameof(DataScenarios), Skip = NoData)]
    public async Task Inserted_suppliers_get_their_own_etags()
    {
        var first = $"smoke-{Guid.NewGuid():N}";
        var second = $"smoke-{Guid.NewGuid():N}";

        using var firstCreated = await PostAsync("/odata/Suppliers", $$"""{"Code":"{{first}}","Name":"First Supplies"}""");
        using var secondCreated = await PostAsync("/odata/Suppliers", $$"""{"Code":"{{second}}","Name":"Second Supplies"}""");
        firstCreated.StatusCode.Should().Be(HttpStatusCode.Created);
        secondCreated.StatusCode.Should().Be(HttpStatusCode.Created);

        using var firstRead = await GetAsync($"/odata/Suppliers('{first}')");
        using var secondRead = await GetAsync($"/odata/Suppliers('{second}')");
        firstRead.Headers.ETag.Should().NotBeNull();
        secondRead.Headers.ETag.Should().NotBeNull();
        firstRead.Headers.ETag!.ToString().Should().NotBe(secondRead.Headers.ETag!.ToString());

        using var firstDeleted = await DeleteAsync($"/odata/Suppliers('{first}')", ifMatch: null);
        using var secondDeleted = await DeleteAsync($"/odata/Suppliers('{second}')", ifMatch: null);
        firstDeleted.StatusCode.Should().Be(HttpStatusCode.NoContent);
        secondDeleted.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact(SkipUnless = nameof(DataScenarios), Skip = NoData)]
    public async Task Function_with_a_scalar_result()
    {
        using var response = await GetAsync("/odata/PriceCount(minPrice=10)");

        // Hammer (10) and Saw (20) are the only products of tenant 1 that cost at least 10.
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        json.RootElement.GetProperty("value").GetInt32().Should().Be(2);
    }

    [Fact(SkipUnless = nameof(DataScenarios), Skip = NoData)]
    public async Task Composable_function_with_query_options()
    {
        using var response = await GetAsync("/odata/CheapProducts(maxPrice=15)?$top=1&$count=true");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        json.RootElement.GetProperty("value").GetArrayLength().Should().Be(1);
        json.RootElement.GetProperty("@odata.count").GetInt32().Should().Be(TenantOneProducts - 1);
    }

    [Fact(SkipUnless = nameof(DataScenarios), Skip = NoData)]
    public async Task Bound_function_with_a_complex_result()
    {
        using var response = await GetAsync("/odata/Categories(1)/CategorySummary()");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        json.RootElement.GetProperty("Products").GetInt32().Should().Be(TenantOneProducts);
    }

    [Fact(SkipUnless = nameof(DataScenarios), Skip = NoData)]
    public async Task Bound_action_with_a_json_body()
    {
        var name = $"Smoke{Guid.NewGuid():N}";
        using var created = await PostAsync("/odata/Products", $$"""{"Name":"{{name}}","Price":5,"CategoryId":1}""", tenant: "3");
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var location = created.Headers.Location!.ToString();

        using var discontinued = await PostAsync(location + "/Discontinue", """{"reason":"smoke"}""", tenant: "3");
        using var anonymous = await SendAsync(HttpMethod.Post, location + "/Discontinue", new StringContent("""{"reason":"smoke"}""", Encoding.UTF8, "application/json"), user: null, tenant: "3");

        discontinued.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var json = await Json(discontinued))
        {
            json.RootElement.GetProperty("Discontinued").GetBoolean().Should().BeTrue();
        }

        anonymous.StatusCode.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);
    }

    [Fact(SkipUnless = nameof(DataScenarios), Skip = NoData)]
    public async Task Hidden_cost_price()
    {
        // The sample's ConfigureApi hides Product.CostPrice. Reads load it and reset it before the serializer sees the
        // entity, and a write resets it after its commit: under trimming too, where the reset uses the compiled model.
        var name = $"Smoke{Guid.NewGuid():N}";
        using var created = await PostAsync("/odata/Products", $$"""{"Name":"{{name}}","Price":5,"CategoryId":1}""", tenant: "3");
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var location = created.Headers.Location!.ToString();
        using var discontinued = await PostAsync(location + "/Discontinue", """{"reason":"smoke"}""", tenant: "3");
        using var hammer = await GetAsync("/odata/Products(1)");
        using var expanded = await GetAsync("/odata/Categories(1)?$expand=Products($filter=Id le 2)");
        using var filtered = await GetAsync("/odata/Products?$filter=CostPrice gt 1");
        using var unknown = await GetAsync("/odata/Products?$filter=NoSuchOne gt 1");

        foreach (var response in new[] { created, discontinued, hammer, expanded })
        {
            var body = await response.Content.ReadAsStringAsync(Ct);
            response.IsSuccessStatusCode.Should().BeTrue(body);
            body.Should().Contain("\"Price\":").And.NotContain("CostPrice").And.NotContain("6.4271").And.NotContain("13.5829");
        }

        // Refused as an unknown property is.
        unknown.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        filtered.StatusCode.Should().Be(unknown.StatusCode);
        (await filtered.Content.ReadAsStringAsync(Ct)).Replace("CostPrice", "NoSuchOne", StringComparison.Ordinal)
            .Should().Be(await unknown.Content.ReadAsStringAsync(Ct));
    }

    private static async Task<JsonDocument> Json(HttpResponseMessage response)
        => await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);

    private static List<string?> Names(JsonDocument json)
        => [.. json.RootElement.GetProperty("value").EnumerateArray().Select(e => e.GetProperty("Name").GetString())];

    private Task<HttpResponseMessage> GetAsync(string url, string? user = "alice", string? tenant = "1")
        => SendAsync(HttpMethod.Get, url, null, user, tenant);

    private Task<HttpResponseMessage> PostAsync(string url, string body, string? user = "alice", string? tenant = "1")
        => SendAsync(HttpMethod.Post, url, new StringContent(body, Encoding.UTF8, "application/json"), user, tenant);

    private Task<HttpResponseMessage> PatchAsync(string url, string body, string? ifMatch, string? user = "alice", string? tenant = "1")
        => SendAsync(HttpMethod.Patch, url, new StringContent(body, Encoding.UTF8, "application/json"), user, tenant, ifMatch);

    private Task<HttpResponseMessage> DeleteAsync(string url, string? ifMatch, string? user = "alice", string? tenant = "1")
        => SendAsync(HttpMethod.Delete, url, null, user, tenant, ifMatch);

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, HttpContent? content, string? user, string? tenant, string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, url) { Content = content };
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        if (user is not null)
        {
            request.Headers.Add(Samples.Shop.HeaderAuthenticationHandler.UserHeader, user);
        }

        if (tenant is not null)
        {
            request.Headers.Add("X-Tenant", tenant);
        }

        return await Client.SendAsync(request, Ct);
    }
}
