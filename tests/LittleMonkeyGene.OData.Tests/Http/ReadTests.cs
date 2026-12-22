using System.Net;
using System.Text.Json;
using LittleMonkeyGene.OData.Tests.Models;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.OData.Tests.Http;

public sealed class ReadTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Reads_a_set_filtered_by_tenant()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync("/odata/Products", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        json.RootElement.GetProperty("@odata.context").GetString().Should().EndWith("/odata/$metadata#Products");
        Names(json).Should().BeEquivalentTo("Hammer", "Saw");
    }

    [Fact]
    public async Task Key_lookup()
    {
        await using var shop = await ShopFactory.StartAsync();
        var client = shop.Client();

        var found = await client.GetAsync("/odata/Products(1)", Ct);
        var otherTenant = await client.GetAsync("/odata/Products(3)", Ct);

        found.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var json = await Json(found))
        {
            json.RootElement.GetProperty("Name").GetString().Should().Be("Hammer");
            json.RootElement.GetProperty("Price").GetDouble().Should().Be(10.0);
            json.RootElement.GetProperty("Status").GetString().Should().Be("Active");
            json.RootElement.GetProperty("@odata.context").GetString().Should().EndWith("/odata/$metadata#Products/$entity");
        }

        otherTenant.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var error = await ErrorOf(otherTenant);
        error.Code.Should().Be("NotFound");
        error.Message.Should().Be("There is no Products with key 3.");
    }

    [Fact]
    public async Task Missing_composite_and_string_keys_name_the_key()
    {
        // The composite key on the ledger's line items: the sample's stock levels are nested-only.
        await using var ledger = await LedgerHost.StartAsync();
        await using var shop = await ShopFactory.StartAsync();

        var composite = await ledger.Client.GetAsync("/odata/LineItems(OrderNo=1,LineNo=99)", Ct);
        var reordered = await ledger.Client.GetAsync("/odata/LineItems(LineNo=99,OrderNo=1)", Ct);
        var text = await shop.Client().GetAsync("/odata/Suppliers('Nobody')", Ct);

        composite.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ErrorOf(composite)).Message.Should().Be("There is no LineItems with key (1, 99).");
        (await ErrorOf(reordered)).Message.Should().Be("There is no LineItems with key (1, 99).");
        (await ErrorOf(text)).Message.Should().Be("There is no Suppliers with key Nobody.");
    }

    [Fact]
    public async Task Metadata_marks_generated_keys_computed_and_setterless_properties_read_only()
    {
        await using var host = await LedgerHost.StartAsync();

        var metadata = await host.Client.GetStringAsync("/odata/$metadata", Ct);

        var csdl = System.Xml.Linq.XDocument.Parse(metadata);
        System.Xml.Linq.XNamespace edm = "http://docs.oasis-open.org/odata/ns/edm";
        IEnumerable<System.Xml.Linq.XElement> Annotations(string type, string property)
            => csdl.Descendants(edm + "EntityType").Single(e => (string?)e.Attribute("Name") == type)
                .Elements(edm + "Property").Single(p => (string?)p.Attribute("Name") == property)
                .Elements(edm + "Annotation");

        Annotations("Account", "Id").Should().Contain(a => (string?)a.Attribute("Term") == "Org.OData.Core.V1.Computed");
        var permissions = Annotations("Branch", "Region").Single(a => (string?)a.Attribute("Term") == "Org.OData.Core.V1.Permissions");
        ((string?)permissions.Attribute("EnumMember") ?? (string?)permissions.Element(edm + "EnumMember")).Should().Be("Org.OData.Core.V1.Permission/Read");
        Annotations("LineItem", "OrderNo").Should().BeEmpty();
    }

    [Fact]
    public async Task Composite_key_in_any_order_reads_the_same_row()
    {
        await using var host = await LedgerHost.StartAsync();

        var inOrder = await host.Client.GetAsync("/odata/LineItems(OrderNo=1,LineNo=2)", Ct);
        var reordered = await host.Client.GetAsync("/odata/LineItems(LineNo=2,OrderNo=1)", Ct);

        inOrder.StatusCode.Should().Be(HttpStatusCode.OK);
        reordered.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await inOrder.Content.ReadAsStringAsync(Ct);
        body.Should().Contain("\"Text\":\"1-2\"");
        (await reordered.Content.ReadAsStringAsync(Ct)).Should().Be(body);
    }

    [Fact]
    public async Task Composite_key()
    {
        await using var shop = await ShopFactory.StartAsync();

        // Stock levels are nested-only in the sample, so the composite key is addressed through the product.
        var response = await shop.Client().GetAsync("/odata/Products(1)/StockLevels(ProductId=1,Warehouse='North')", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        json.RootElement.GetProperty("Quantity").GetInt32().Should().Be(5);
    }

    [Fact]
    public async Task String_keys_with_escapes()
    {
        await using var shop = await ShopFactory.StartAsync();
        var client = shop.Client();

        var slash = await client.GetAsync("/odata/Suppliers('A%2FB')", Ct);
        var quote = await client.GetAsync("/odata/Suppliers('O''Brien')", Ct);

        slash.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var json = await Json(slash))
        {
            json.RootElement.GetProperty("Code").GetString().Should().Be("A/B");
            json.RootElement.GetProperty("Name").GetString().Should().Be("Slash Supplies");
        }

        quote.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var json = await Json(quote))
        {
            json.RootElement.GetProperty("Code").GetString().Should().Be("O'Brien");
        }
    }

    [Fact]
    public async Task Collection_navigation()
    {
        await using var shop = await ShopFactory.StartAsync();
        var client = shop.Client();

        var tools = await client.GetAsync("/odata/Categories(1)/Products", Ct);
        var garden = await client.GetAsync("/odata/Categories(2)/Products", Ct);
        var missing = await client.GetAsync("/odata/Categories(99)/Products", Ct);

        tools.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var json = await Json(tools))
        {
            Names(json).Should().BeEquivalentTo("Hammer", "Saw");
        }

        garden.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var json = await Json(garden))
        {
            json.RootElement.GetProperty("value").GetArrayLength().Should().Be(0);
        }

        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ErrorOf(missing)).Message.Should().Be("There is no Categories with key 99.");
    }

    [Fact]
    public async Task Collection_navigation_applies_filter_orderby_and_select()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync("/odata/Categories(1)/Products?$filter=Price gt 5&$orderby=Price desc&$select=Name", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        Names(json).Should().Equal("Saw", "Hammer");
        Members(json.RootElement.GetProperty("value")[0]).Should().BeEquivalentTo("Id", "Name");
    }

    [Fact]
    public async Task Reference_navigation()
    {
        await using var shop = await ShopFactory.StartAsync();
        var client = shop.Client();

        var category = await client.GetAsync("/odata/Products(1)/Category", Ct);
        var hiddenParent = await client.GetAsync("/odata/Products(3)/Category", Ct);

        category.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var json = await Json(category))
        {
            json.RootElement.GetProperty("Name").GetString().Should().Be("Tools");
        }

        hiddenParent.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ErrorOf(hiddenParent)).Message.Should().Be("There is no Products with key 3.");
    }

    [Fact]
    public async Task Reference_navigation_to_a_hidden_target_is_204()
    {
        // The sample's categories are never hidden, so this uses the test host with a category filter.
        await using var host = await ODataTestHost.StartAsync(
            model: m => m.Reference<Product, Category>("Category", p => p.Category),
            categories: c => c.Filter<HiddenCategoryFilter>());
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ShopContext>();
            context.Products.Add(new Product { Id = 1, Name = "Rake", Category = new Category { Id = 1, Name = "Hidden" } });
            await context.SaveChangesAsync(Ct);
        }

        var response = await host.Client.GetAsync("/odata/Products(1)/Category", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await response.Content.ReadAsStringAsync(Ct)).Should().BeEmpty();
        response.Headers.GetValues("OData-Version").Should().Equal("4.0");
    }

    [Fact]
    public async Task Count_is_plain_text_with_the_odata_version()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync("/odata/Products/$count", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/plain");
        response.Content.Headers.ContentType.CharSet.Should().Be("utf-8");
        response.Headers.GetValues("OData-Version").Should().Equal("4.0");
    }

    [Theory]
    [InlineData("$orderby=Name&$orderby=Price")]
    [InlineData("$filter=Price gt 1&$FILTER=Price gt 2")]
    [InlineData("$top=1&$top=2")]
    [InlineData("$skip=1&$skip=2")]
    [InlineData("$count=true&$count=false")]
    [InlineData("$select=Name&$select=Price")]
    public async Task Repeated_system_query_option_is_400(string query)
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync("/odata/Products?" + query, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync(Ct)).Should().Contain("more than once");
    }

    [Fact]
    public async Task Filter_through_navigation_cannot_match_hidden_rows()
    {
        await using var shop = await ShopFactory.StartAsync();
        var client = shop.Client();

        var drill = await client.GetAsync("/odata/Categories?$filter=" + Uri.EscapeDataString("Products/any(p: p/Name eq 'Drill')"), Ct);
        var hammer = await client.GetAsync("/odata/Categories?$filter=" + Uri.EscapeDataString("Products/any(p: p/Name eq 'Hammer')"), Ct);

        drill.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var json = await Json(drill))
        {
            json.RootElement.GetProperty("value").GetArrayLength().Should().Be(0);
        }

        using (var json = await Json(hammer))
        {
            Names(json).Should().Equal("Tools");
        }
    }

    [Fact]
    public async Task Filter_through_navigation_cannot_match_a_hidden_category()
    {
        await using var shop = await ShopFactory.StartAsync();
        var client = shop.Client(tenant: "2");

        var archive = await client.GetAsync("/odata/Products?$filter=" + Uri.EscapeDataString("Category/Name eq 'Archive'"), Ct);
        var tools = await client.GetAsync("/odata/Products?$filter=" + Uri.EscapeDataString("Category/Name eq 'Tools'"), Ct);

        archive.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var json = await Json(archive))
        {
            Names(json).Should().BeEmpty();
        }

        using (var json = await Json(tools))
        {
            Names(json).Should().Equal("Drill");
        }
    }

    [Theory]
    [InlineData("Category/Name", new[] { "Torch", "Drill", "Lantern" })]
    [InlineData("Category/Name desc", new[] { "Drill", "Torch", "Lantern" })]
    public async Task Orderby_through_navigation_does_not_sort_on_a_hidden_category(string orderby, string[] expected)
    {
        // Tenant 2's Lantern is in the hidden Archive category, Drill in Tools and Torch in Accessories. Sorting on the
        // hidden name would put Lantern between the two (Accessories < Archive < Tools) in either direction; the core
        // puts rows whose reference is hidden after the others instead, so the hidden name never decides a position.
        await using var shop = await ShopFactory.StartAsync();
        await using (var scope = shop.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<Samples.Shop.ShopContext>();
            var accessories = new Samples.Shop.Category { Id = 4, Name = "Accessories" };
            context.Categories.Add(accessories);
            context.Products.Add(new Samples.Shop.Product { Id = 5, Name = "Torch", Price = 12.0, TenantId = 2, Category = accessories });
            await context.SaveChangesAsync(Ct);
        }

        var response = await shop.Client(tenant: "2").GetAsync("/odata/Products?$orderby=" + Uri.EscapeDataString(orderby), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        Names(json).Should().Equal(expected);
    }

    [Fact]
    public async Task Option_names_are_case_insensitive()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync("/odata/Products?$FILTER=Price gt 15", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        Names(json).Should().Equal("Saw");
    }

    [Theory]
    [InlineData("Price desc", new[] { "Saw", "Hammer" })]
    [InlineData("Name", new[] { "Hammer", "Saw" })]
    [InlineData("Name desc", new[] { "Saw", "Hammer" })]
    [InlineData("Id desc", new[] { "Saw", "Hammer" })]
    [InlineData("Discontinued desc,Name", new[] { "Saw", "Hammer" })]
    [InlineData("Category/Name,Id", new[] { "Hammer", "Saw" })]
    [InlineData("Category/Name,Id desc", new[] { "Saw", "Hammer" })]
    public async Task Orderby_int_double_string_and_navigation(string orderby, string[] expected)
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync("/odata/Products?$orderby=" + Uri.EscapeDataString(orderby), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        Names(json).Should().Equal(expected);
    }

    [Fact]
    public async Task Select_shapes_the_response()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync("/odata/Products?$select=Name", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        var items = json.RootElement.GetProperty("value").EnumerateArray().ToList();
        items.Should().HaveCount(2);
        items.Should().AllSatisfy(item => Members(item).Should().BeEquivalentTo("Id", "Name"));
    }

    [Fact]
    public async Task Select_on_a_key_lookup_keeps_the_key()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync("/odata/Products(1)/StockLevels(ProductId=1,Warehouse='North')?$select=Quantity", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        Members(json.RootElement).Should().BeEquivalentTo("ProductId", "Warehouse", "Quantity");
    }

    [Fact]
    public async Task Anonymous_read_of_products_is_challenged()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client(user: null).GetAsync("/odata/Products", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Anonymous_read_of_categories_is_allowed()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client(user: null).GetAsync("/odata/Categories", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        Names(json).Should().BeEquivalentTo("Tools", "Garden");
    }

    [Fact]
    public async Task Read_authorizer_denies_navigation_target()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client(user: null).GetAsync("/odata/Categories(1)/Products", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("/odata/Products?$filter=Price add 1 gt 5", "Add")]
    [InlineData("/odata/Products?$filter=year(Name) eq 1", "year")]
    [InlineData("/odata/Products?$select=Category", "only properties can be selected")]
    [InlineData("/odata/Products?$orderby=length(Name)", "$orderby")]
    [InlineData("/odata/Products(1)?$orderby=Name", "$orderby")]
    [InlineData("/odata/Products(1)?$top=1", "$top")]
    public async Task Unsupported_filter_is_400_named(string url, string named)
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync(url, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Contain(named);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData(" 1")]
    public async Task Malformed_tenant_header_is_400(string tenant)
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client(tenant: tenant).GetAsync("/odata/Products", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Be("X-Tenant must be a positive number.");
    }

    [Fact]
    public async Task Missing_tenant_fails_closed()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client(tenant: null).GetAsync("/odata/Products", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        var body = await response.Content.ReadAsStringAsync(Ct);
        body.Should().NotContain("Hammer").And.NotContain("Saw").And.NotContain("Drill");
    }

    private static async Task<JsonDocument> Json(HttpResponseMessage response)
        => await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);

    private static List<string?> Names(JsonDocument json)
        => [.. json.RootElement.GetProperty("value").EnumerateArray().Select(e => e.GetProperty("Name").GetString())];

    private static List<string> Members(JsonElement item)
        => [.. item.EnumerateObject().Select(p => p.Name).Where(n => !n.StartsWith('@'))];

    private static async Task<(string? Code, string? Message)> ErrorOf(HttpResponseMessage response)
    {
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
        using var json = await Json(response);
        var error = json.RootElement.GetProperty("error");
        return (error.GetProperty("code").GetString(), error.GetProperty("message").GetString());
    }
}
