using System.Net;
using System.Text;
using System.Text.Json;
using LittleMonkeyGene.Samples.Shop;
using LittleMonkeyGene.Samples.Tenancy;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene.OData.Tests.Http;

public sealed class InsertTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Creates_and_returns_201_with_location()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().PostAsync("/odata/Products", Body("""{"Name":"Chisel","Price":5,"CategoryId":1}"""), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var row = await SingleProductAsync(shop, "Chisel");
        row.Should().NotBeNull();
        row!.TenantId.Should().Be(1);
        row.Price.Should().Be(5);
        response.Headers.Location!.ToString().Should().EndWith($"/odata/Products({row.Id})");
        response.Headers.Location.IsAbsoluteUri.Should().BeTrue();
        response.Headers.GetValues("OData-EntityId").Should().Equal(response.Headers.Location.ToString());
        using var json = await Json(response);
        json.RootElement.GetProperty("TenantId").GetInt32().Should().Be(1);
        json.RootElement.GetProperty("Id").GetInt32().Should().Be(row.Id);
        json.RootElement.GetProperty("Name").GetString().Should().Be("Chisel");
        json.RootElement.GetProperty("@odata.context").GetString().Should().EndWith("/odata/$metadata#Products/$entity");
    }

    [Fact]
    public async Task Validation_hook_rejects_with_400()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().PostAsync("/odata/Products", Body("""{"Name":"Chisel","Price":-1,"CategoryId":1}"""), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Be("The price cannot be negative.");
        (await SingleProductAsync(shop, "Chisel")).Should().BeNull();
    }

    [Fact]
    public async Task Generated_key_is_ignored()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().PostAsync("/odata/Products", Body("""{"Id":42,"Name":"Chisel","Price":5,"CategoryId":1}"""), Ct);

        // OData 4.01 §11.4.2: a computed property, a generated key included, is ignored on insert.
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var row = await SingleProductAsync(shop, "Chisel");
        row.Should().NotBeNull();
        row!.Id.Should().NotBe(42);
    }

    [Fact]
    public async Task Generated_key_and_token_in_the_body_are_ignored()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await host.Client.PostAsync(
            "/odata/Accounts",
            Body("""{"Id":42,"Name":"New","Balance":1,"Version":"33333333-3333-3333-3333-333333333333"}"""),
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var account = await host.InScopeAsync(c => c.Accounts.AsNoTracking().SingleAsync(a => a.Name == "New", Ct));
        account.Id.Should().NotBe(42, "the database chose the id");
        account.Version.Should().NotBe(new Guid("33333333-3333-3333-3333-333333333333"));
        response.Headers.Location!.ToString().Should().EndWith($"/odata/Accounts({account.Id})");
    }

    [Fact]
    public async Task Ignored_values_are_not_read_on_insert()
    {
        await using var host = await LedgerHost.StartAsync();

        // A fresh client-side object often carries null or a placeholder for what the server sets.
        var response = await host.Client.PostAsync(
            "/odata/Accounts",
            Body("""{"Id":null,"Name":"Fresh","Balance":1,"Version":"not a guid"}"""),
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var account = await host.InScopeAsync(c => c.Accounts.AsNoTracking().SingleAsync(a => a.Name == "Fresh", Ct));
        account.Id.Should().BePositive();
    }

    [Fact]
    public async Task Read_only_and_generated_properties_are_ignored_on_insert()
    {
        await using var host = await LedgerHost.StartAsync();

        var branch = await host.Client.PostAsync("/odata/Branches", Body("""{"Name":"East","Region":"South"}"""), Ct);
        var memo = await host.Client.PostAsync("/odata/Memos", Body("""{"Text":"new","Revision":9}"""), Ct);

        branch.StatusCode.Should().Be(HttpStatusCode.Created);
        memo.StatusCode.Should().Be(HttpStatusCode.Created);
        (await host.InScopeAsync(c => c.Branches.AsNoTracking().SingleAsync(b => b.Name == "East", Ct))).Region.Should().Be("North");
        (await host.InScopeAsync(c => c.Memos.AsNoTracking().SingleAsync(m => m.Text == "new", Ct))).Revision.Should().NotBe(9);
    }

    [Fact]
    public async Task Database_default_and_update_only_generated_values_are_taken_on_insert()
    {
        await using var host = await LedgerHost.StartAsync();

        // Core.ComputedDefaultValue and Core.Immutable: the client may give both on insert.
        var given = await host.Client.PostAsync(
            "/odata/Memos",
            Body("""{"Text":"given","Priority":7,"Stamped":"2020-01-02T03:04:05Z"}"""),
            Ct);
        var defaulted = await host.Client.PostAsync("/odata/Memos", Body("""{"Text":"defaulted"}"""), Ct);

        given.StatusCode.Should().Be(HttpStatusCode.Created);
        defaulted.StatusCode.Should().Be(HttpStatusCode.Created);
        var saved = await host.InScopeAsync(c => c.Memos.AsNoTracking().SingleAsync(m => m.Text == "given", Ct));
        saved.Priority.Should().Be(7);
        saved.Stamped.Should().Be(new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero));
        var fallback = await host.InScopeAsync(c => c.Memos.AsNoTracking().SingleAsync(m => m.Text == "defaulted", Ct));
        fallback.Priority.Should().Be(3, "the database default applies when the body gives none");
        fallback.Stamped.Should().BeNull();
    }

    [Fact]
    public async Task Client_supplied_key_is_taken()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await host.Client.PostAsync("/odata/LineItems", Body("""{"OrderNo":7,"LineNo":3,"Text":"7-3"}"""), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        (await host.InScopeAsync(c => c.LineItems.AsNoTracking().AnyAsync(l => l.OrderNo == 7 && l.LineNo == 3, Ct))).Should().BeTrue();
    }

    [Fact]
    public async Task Other_tenant_is_refused()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().PostAsync("/odata/Products", Body("""{"Name":"Chisel","Price":5,"CategoryId":1,"TenantId":2}"""), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Be("A product can only be added to your own tenant.");
        (await SingleProductAsync(shop, "Chisel")).Should().BeNull();
    }

    [Fact]
    public async Task Own_tenant_given_explicitly_is_accepted()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().PostAsync("/odata/Products", Body("""{"Name":"Chisel","Price":5,"CategoryId":1,"TenantId":1}"""), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        (await SingleProductAsync(shop, "Chisel"))!.TenantId.Should().Be(1);
    }

    [Fact]
    public async Task Supplier_gets_the_callers_tenant()
    {
        // TenantStamp is written for ITenantOwned, so it stamps a supplier as it stamps a product, and TenantFilter
        // then shows the supplier to its own tenant only.
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client(tenant: "2").PostAsync("/odata/Suppliers", Body("""{"Code":"T2","Name":"Second Supplies"}"""), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        using (var json = await Json(response))
        {
            json.RootElement.GetProperty("TenantId").GetInt32().Should().Be(2);
        }

        (await SingleSupplierAsync(shop, "T2"))!.TenantId.Should().Be(2);
        (await shop.Client(tenant: "2").GetAsync("/odata/Suppliers('T2')", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await shop.Client(tenant: "1").GetAsync("/odata/Suppliers('T2')", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Supplier_for_another_tenant_is_refused()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client(tenant: "2").PostAsync("/odata/Suppliers", Body("""{"Code":"T1","Name":"x","TenantId":1}"""), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Be("A supplier can only be added to your own tenant.");
        (await SingleSupplierAsync(shop, "T1")).Should().BeNull();
    }

    [Fact]
    public async Task Duplicate_key_is_409()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().PostAsync("/odata/Suppliers", Body("""{"Code":"A/B","Name":"x"}"""), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var body = await response.Content.ReadAsStringAsync(Ct);
        body.Should().NotContainEquivalentOf("UNIQUE").And.NotContainEquivalentOf("constraint");
        (await ErrorOf(response)).Code.Should().Be("Conflict");
        await using var scope = shop.Services.CreateAsyncScope();
        var suppliers = await scope.ServiceProvider.GetRequiredService<ShopContext>().Suppliers.Where(s => s.Code == "A/B").ToListAsync(Ct);
        suppliers.Should().ContainSingle().Which.Name.Should().Be("Slash Supplies");
    }

    [Fact]
    public async Task Response_is_re_read_through_filters()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().PostAsync("/odata/Products", Body("""{"Name":"Chisel","Price":5,"CategoryId":1,"Status":"Retired"}"""), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var row = await SingleProductAsync(shop, "Chisel");
        row.Should().NotBeNull();
        row!.Status.Should().Be(ProductStatus.Retired);
        response.Headers.Location!.ToString().Should().EndWith($"/odata/Products({row.Id})");
        (await response.Content.ReadAsByteArrayAsync(Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task Return_minimal_is_204()
    {
        await using var shop = await ShopFactory.StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/odata/Products")
        {
            Content = Body("""{"Name":"Chisel","Price":5,"CategoryId":1}"""),
        };
        request.Headers.Add("Prefer", "return=minimal");

        var response = await shop.Client().SendAsync(request, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var row = await SingleProductAsync(shop, "Chisel");
        row.Should().NotBeNull();
        response.Headers.Location!.ToString().Should().EndWith($"/odata/Products({row!.Id})");
        response.Headers.GetValues("OData-EntityId").Should().Equal(response.Headers.Location.ToString());
        response.Headers.GetValues("Preference-Applied").Should().Equal("return=minimal");
        response.Headers.GetValues("OData-Version").Should().Equal("4.0");
    }

    [Fact]
    public async Task Non_json_body_is_415()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().PostAsync(
            "/odata/Products",
            new StringContent("""{"Name":"Chisel","Price":5,"CategoryId":1}""", Encoding.UTF8, "text/plain"),
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.UnsupportedMediaType);
        (await SingleProductAsync(shop, "Chisel")).Should().BeNull();
    }

    [Theory]
    [InlineData("""{"Name":"Chisel","Price":5,"CategoryId":1,"Category":{"Name":"x"}}""")]
    [InlineData("""{"Name":"Chisel","Price":5,"CategoryId":1,"Category@odata.bind":"Categories(1)"}""")]
    public async Task Navigation_in_body_is_400(string body)
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().PostAsync("/odata/Products", Body(body), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Contain("'Category'");
        (await SingleProductAsync(shop, "Chisel")).Should().BeNull();
    }

    [Theory]
    [InlineData("""{"Name":"Chisel","Price":5,"CategoryId":1,"Colour":"red"}""", "Colour")]
    [InlineData("""{"Name":"Chisel","Price":"abc","CategoryId":1}""", "Price")]
    [InlineData("""{"Name":null,"Price":5,"CategoryId":1}""", "Name")]
    public async Task Bad_bodies_are_400_naming_the_property(string body, string property)
    {
        await using var shop = await ShopFactory.StartAsync();
        var before = await ProductCountAsync(shop);

        var response = await shop.Client().PostAsync("/odata/Products", Body(body), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Contain($"'{property}'");
        (await ProductCountAsync(shop)).Should().Be(before);
    }

    [Fact]
    public async Task Anonymous_insert_is_challenged()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client(user: null).PostAsync("/odata/Products", Body("""{"Name":"Chisel","Price":5,"CategoryId":1}"""), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await SingleProductAsync(shop, "Chisel")).Should().BeNull();
    }

    [Fact]
    public async Task String_key_location_is_quoted_and_escaped()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().PostAsync("/odata/Suppliers", Body("""{"Code":"O'Hara/2","Name":"x"}"""), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created);

        // ODataLib's URI builder doubles the quote and percent-encodes it; the location reads back the new entity.
        response.Headers.Location!.OriginalString.Should().EndWith("/odata/Suppliers('O%27%27Hara%2F2')");
        var reread = await shop.Client().GetAsync(response.Headers.Location, Ct);
        reread.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(reread);
        json.RootElement.GetProperty("Code").GetString().Should().Be("O'Hara/2");
    }

    [Fact]
    public async Task Composite_key_location()
    {
        // On the ledger's line items: the sample's stock levels are nested-only, so nothing inserts one over OData.
        await using var host = await LedgerHost.StartAsync();

        var response = await host.Client.PostAsync("/odata/LineItems", Body("""{"OrderNo":7,"LineNo":3,"Text":"7-3"}"""), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        response.Headers.Location!.OriginalString.Should().EndWith("/odata/LineItems(OrderNo=7,LineNo=3)");
        using var json = await Json(response);
        json.RootElement.GetProperty("Text").GetString().Should().Be("7-3");
    }

    [Fact]
    public async Task Duplicate_key_is_logged()
    {
        await using var shop = await ShopFactory.StartAsync();
        var logs = new List<(LogLevel Level, Exception? Exception)>();
        await using var logged = shop.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<ILoggerProvider>(new ListLoggerProvider(logs))));
        var client = logged.CreateClient();
        client.DefaultRequestHeaders.Add("X-User", "alice");
        client.DefaultRequestHeaders.Add("X-Tenant", "1");

        var response = await client.PostAsync("/odata/Suppliers", Body("""{"Code":"A/B","Name":"x"}"""), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        logs.Should().Contain(e => e.Level == LogLevel.Warning && e.Exception is DbUpdateException);
    }

    [Fact]
    public async Task Query_options_are_refused_on_post()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().PostAsync("/odata/Products?$select=Name", Body("""{"Name":"Chisel","Price":5,"CategoryId":1}"""), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Contain("$select");
        (await SingleProductAsync(shop, "Chisel")).Should().BeNull();
    }

    [Fact]
    public async Task Failed_read_back_after_commit_is_201_without_body_and_logged()
    {
        await using var host = await ODataTestHost.StartAsync(products: p => p.Filter<FailingProductFilter>());
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<Models.ShopContext>();
            context.Categories.Add(new Models.Category { Id = 1, Name = "Tools" });
            await context.SaveChangesAsync(Ct);
        }

        var response = await host.Client.PostAsync("/odata/Products", Body("""{"Name":"Chisel","Price":5,"CategoryId":1}"""), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        int id;
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<Models.ShopContext>();
            id = (await context.Products.AsNoTracking().SingleAsync(p => p.Name == "Chisel", Ct)).Id;
        }

        response.Headers.Location!.ToString().Should().EndWith($"/odata/Products({id})");
        response.Headers.GetValues("OData-EntityId").Should().Equal(response.Headers.Location.ToString());
        (await response.Content.ReadAsByteArrayAsync(Ct)).Should().BeEmpty();
        host.Logs.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Exception is InvalidOperationException);
        host.Logs.Entries.Should().NotContain(e => e.Level >= LogLevel.Error);
    }

    [Fact]
    public async Task After_commit_hook_that_throws_is_logged_once_and_the_insert_still_answers_201()
    {
        await using var host = await ODataTestHost.StartAsync(products: p => p.AfterInsertCommitted<ThrowingAfterCommit>());
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<Models.ShopContext>();
            context.Categories.Add(new Models.Category { Id = 1, Name = "Tools" });
            await context.SaveChangesAsync(Ct);
        }

        var response = await host.Client.PostAsync("/odata/Products", Body("""{"Name":"Nail","Price":1,"CategoryId":1}"""), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        host.Logs.Entries.Where(r => r.Level == LogLevel.Error && r.Message.Contains("After-commit hook ThrowingAfterCommit failed"))
            .Should().ContainSingle()
            .Which.Category.Should().Be("LittleMonkeyGene");
    }

    [Fact]
    public async Task Body_over_the_limit_with_a_content_length_is_413()
    {
        await using var host = await ODataTestHost.StartAsync(configure: o => o.MaxBodySize = 64);

        var response = await host.Client.PostAsync("/odata/Products", Body("{\"Name\":\"" + new string('x', 100) + "\",\"Price\":5,\"CategoryId\":1}"), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        var (code, message) = await ErrorOf(response);
        code.Should().Be("PayloadTooLarge");
        message.Should().Contain("64 bytes");
    }

    [Fact]
    public async Task Body_over_the_limit_without_a_content_length_is_413()
    {
        await using var host = await ODataTestHost.StartAsync(configure: o => o.MaxBodySize = 64);
        var bytes = Encoding.UTF8.GetBytes("{\"Name\":\"" + new string('x', 100) + "\",\"Price\":5,\"CategoryId\":1}");
        var content = new StreamContent(new NonSeekableStream(bytes));
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");

        var response = await host.Client.PostAsync("/odata/Products", content, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        (await ErrorOf(response)).Code.Should().Be("PayloadTooLarge");
    }

    [Fact]
    public async Task Bad_value_is_echoed_only_in_part()
    {
        await using var shop = await ShopFactory.StartAsync();
        var value = new string('y', 1000);

        var response = await shop.Client().PostAsync("/odata/Products", Body("{\"Name\":\"Chisel\",\"Price\":\"" + value + "\",\"CategoryId\":1}"), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var message = (await ErrorOf(response)).Message!;
        message.Should().Contain("Price").And.NotContain(value);
        message.Length.Should().BeLessThan(200);
    }

    private static StringContent Body(string json) => new(json, Encoding.UTF8, "application/json");

    private static async Task<Product?> SingleProductAsync(ShopFactory shop, string name)
    {
        await using var scope = shop.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ShopContext>();
        return await context.Products.AsNoTracking().SingleOrDefaultAsync(p => p.Name == name, Ct);
    }

    private static async Task<Supplier?> SingleSupplierAsync(ShopFactory shop, string code)
    {
        await using var scope = shop.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ShopContext>().Suppliers.AsNoTracking().SingleOrDefaultAsync(s => s.Code == code, Ct);
    }

    private static async Task<int> ProductCountAsync(ShopFactory shop)
    {
        await using var scope = shop.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ShopContext>().Products.CountAsync(Ct);
    }

    private static async Task<JsonDocument> Json(HttpResponseMessage response)
        => await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);

    private static async Task<(string? Code, string? Message)> ErrorOf(HttpResponseMessage response)
    {
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
        using var json = await Json(response);
        var error = json.RootElement.GetProperty("error");
        return (error.GetProperty("code").GetString(), error.GetProperty("message").GetString());
    }

    private sealed class ListLoggerProvider(List<(LogLevel Level, Exception? Exception)> entries) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new ListLogger(entries);

        public void Dispose()
        {
        }

        private sealed class ListLogger(List<(LogLevel Level, Exception? Exception)> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull
                => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (entries)
                {
                    entries.Add((logLevel, exception));
                }
            }
        }
    }

    private sealed class NonSeekableStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;

        public override long Length => throw new NotSupportedException();
    }
}
