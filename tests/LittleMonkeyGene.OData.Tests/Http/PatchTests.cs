using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LittleMonkeyGene.Samples.Shop;
using LittleMonkeyGene.Samples.Tenancy;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene.OData.Tests.Http;

public sealed class PatchTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Patch_changes_the_given_properties_only()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await PatchAsync(host, "/odata/Accounts(1)", """{"Balance":20}""");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        response.Headers.GetValues("OData-Version").Should().Equal("4.0");
        var account = await AccountAsync(host, 1);
        account.Balance.Should().Be(20);
        account.Name.Should().Be("First");
        account.Version.Should().NotBe(Models.LedgerSeed.FirstVersion);
    }

    [Fact]
    public async Task Composite_key_in_any_order_patches_the_same_row()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await PatchAsync(host, "/odata/LineItems(LineNo=2,OrderNo=1)", """{"Text":"changed"}""");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var rows = await host.InScopeAsync(c => c.LineItems.AsNoTracking()
            .OrderBy(l => l.OrderNo).ThenBy(l => l.LineNo)
            .Select(l => $"{l.OrderNo}-{l.LineNo}:{l.Text}")
            .ToListAsync(Ct));
        rows.Should().Equal("1-2:changed", "2-1:2-1");
    }

    [Fact]
    public async Task Patch_sends_the_new_etag()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await PatchAsync(host, "/odata/Accounts(1)", """{"Balance":20}""");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var etag = response.Headers.ETag!.ToString();
        etag.Should().Be(await ETagOfAsync(host, "/odata/Accounts(1)"));
    }

    [Fact]
    public async Task Etag_from_a_patch_response_is_accepted_by_the_next()
    {
        await using var host = await LedgerHost.StartAsync();

        var first = await PatchAsync(host, "/odata/Accounts(1)", """{"Balance":20}""", ifMatch: await ETagOfAsync(host, "/odata/Accounts(1)"));
        var second = await PatchAsync(host, "/odata/Accounts(1)", """{"Balance":30}""", ifMatch: first.Headers.ETag!.ToString());

        first.StatusCode.Should().Be(HttpStatusCode.NoContent);
        second.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await AccountAsync(host, 1)).Balance.Should().Be(30);
    }

    [Fact]
    public async Task Etag_from_a_feed_is_accepted_by_patch()
    {
        await using var host = await LedgerHost.StartAsync();
        var feed = await host.Client.GetAsync("/odata/Accounts", Ct);
        using var json = await Json(feed);
        var etag = json.RootElement.GetProperty("value").EnumerateArray()
            .Single(e => e.GetProperty("Id").GetInt32() == 1)
            .GetProperty("@odata.etag").GetString()!;

        var response = await PatchAsync(host, "/odata/Accounts(1)", """{"Balance":20}""", ifMatch: etag);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await AccountAsync(host, 1)).Balance.Should().Be(20);
    }

    [Fact]
    public async Task Stale_etag_is_412_and_changes_nothing()
    {
        await using var host = await LedgerHost.StartAsync();
        var etag = await ETagOfAsync(host, "/odata/Accounts(1)");
        await host.InScopeAsync(c => c.Accounts.Where(a => a.Id == 1)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Version, Guid.NewGuid()), Ct));

        var response = await PatchAsync(host, "/odata/Accounts(1)", """{"Balance":20}""", ifMatch: etag);

        response.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
        (await ErrorOf(response)).Code.Should().Be("PreconditionFailed");
        (await AccountAsync(host, 1)).Balance.Should().Be(10);
    }

    [Fact]
    public async Task Shadow_token_patch_checks_the_stamp()
    {
        await using var host = await LedgerHost.StartAsync();
        var etag = await ETagOfAsync(host, "/odata/Postings(1)");

        var first = await PatchAsync(host, "/odata/Postings(1)", """{"Amount":6}""", ifMatch: etag);
        var again = await PatchAsync(host, "/odata/Postings(1)", """{"Amount":8}""", ifMatch: etag);

        first.StatusCode.Should().Be(HttpStatusCode.NoContent);
        again.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
        (await host.InScopeAsync(c => c.Postings.Where(p => p.Id == 1).Select(p => p.Amount).SingleAsync(Ct))).Should().Be(6);
    }

    [Fact]
    public async Task Shadow_token_survives_the_reset_of_a_hidden_property()
    {
        // The write resets the hidden amount and detaches the posting; the shadow stamp lives only in the entry, so the
        // token must be read before the detach.
        await using var host = await LedgerHost.StartAsync(
            model: m => m.Configure(static r => new ApiConfiguration<Models.LedgerContext>(r).Hide<Models.Posting>(p => p.Amount)));
        var before = await ETagOfAsync(host, "/odata/Postings(1)");

        var response = await PatchAsync(host, "/odata/Postings(1)", """{"AccountId":1}""", ifMatch: before);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
        var etag = response.Headers.ETag!.ToString();
        etag.Should().NotBe(before);
        etag.Should().Be(await ETagOfAsync(host, "/odata/Postings(1)"));
        var stored = await host.InScopeAsync(c => c.Postings.AsNoTracking()
            .Where(p => p.Id == 1)
            .Select(p => new { p.Amount, Stamp = EF.Property<long>(p, "Stamp") })
            .SingleAsync(Ct));
        stored.Amount.Should().Be(5);
        stored.Stamp.Should().Be(2);
    }

    [Fact]
    public async Task If_match_star_updates_an_existing_row()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await PatchAsync(host, "/odata/Accounts(1)", """{"Balance":20}""", ifMatch: "*");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await AccountAsync(host, 1)).Balance.Should().Be(20);
    }

    [Fact]
    public async Task If_match_star_on_a_hidden_or_missing_row_is_412_alike()
    {
        await using var host = await LedgerHost.StartAsync();

        var hidden = await PatchAsync(host, "/odata/Accounts(2)", """{"Balance":20}""", ifMatch: "*");
        var missing = await PatchAsync(host, "/odata/Accounts(99)", """{"Balance":20}""", ifMatch: "*");

        hidden.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
        missing.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
        (await ErrorOf(missing)).Should().Be(("PreconditionFailed", "There is no Accounts with key 99."));
        var hiddenBody = await hidden.Content.ReadAsStringAsync(Ct);
        var missingBody = await missing.Content.ReadAsStringAsync(Ct);
        hiddenBody.Should().Contain("There is no Accounts with key 2.");
        hiddenBody.Replace("key 2.", "key 99.", StringComparison.Ordinal).Should().Be(missingBody);
        (await AccountAsync(host, 2)).Balance.Should().Be(0);
    }

    [Fact]
    public async Task Specific_etag_on_a_missing_row_stays_404()
    {
        await using var host = await LedgerHost.StartAsync();
        var etag = await ETagOfAsync(host, "/odata/Accounts(1)");

        var response = await PatchAsync(host, "/odata/Accounts(99)", """{"Balance":20}""", ifMatch: etag);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ErrorOf(response)).Should().Be(("NotFound", "There is no Accounts with key 99."));
    }

    [Fact]
    public async Task Return_representation_answers_200_with_the_entity()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await PatchAsync(host, "/odata/Accounts(1)", """{"Balance":20}""", prefer: "return=representation");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues("Preference-Applied").Should().Equal("return=representation");
        using var json = await Json(response);
        json.RootElement.GetProperty("Balance").GetInt32().Should().Be(20);
        json.RootElement.GetProperty("@odata.etag").GetString().Should().Be(response.Headers.ETag!.ToString());
    }

    [Fact]
    public async Task Return_minimal_is_204_with_the_preference_applied()
    {
        await using var host = await LedgerHost.StartAsync();

        var minimal = await PatchAsync(host, "/odata/Accounts(1)", """{"Balance":20}""", prefer: "return=minimal");
        var plain = await PatchAsync(host, "/odata/Accounts(1)", """{"Balance":30}""");

        minimal.StatusCode.Should().Be(HttpStatusCode.NoContent);
        minimal.Headers.GetValues("Preference-Applied").Should().Equal("return=minimal");
        plain.StatusCode.Should().Be(HttpStatusCode.NoContent);
        plain.Headers.Contains("Preference-Applied").Should().BeFalse("no preference was asked for");
    }

    [Fact]
    public async Task Representation_of_a_row_the_caller_no_longer_sees_is_204()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await PatchAsync(host, "/odata/Accounts(1)", """{"Name":"Hidden"}""", prefer: "return=representation");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await AccountAsync(host, 1)).Name.Should().Be("Hidden");
    }

    [Fact]
    public async Task Key_in_body_is_ignored()
    {
        await using var host = await LedgerHost.StartAsync();

        var same = await PatchAsync(host, "/odata/Accounts(1)", """{"Id":1,"Balance":3}""");
        var other = await PatchAsync(host, "/odata/Accounts(1)", """{"Id":5,"Balance":4}""");

        // OData 4.01 §11.4.3: a key in an update's body is ignored, even one that differs from the URL's.
        same.StatusCode.Should().Be(HttpStatusCode.NoContent);
        other.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await AccountAsync(host, 1)).Balance.Should().Be(4);
        (await host.InScopeAsync(c => c.Accounts.AnyAsync(a => a.Id == 5, Ct))).Should().BeFalse();
    }

    [Fact]
    public async Task Round_trip_of_a_read_is_accepted()
    {
        await using var host = await LedgerHost.StartAsync();
        var read = await host.Client.GetAsync("/odata/Accounts(1)", Ct);
        var body = JsonNode.Parse(await read.Content.ReadAsStringAsync(Ct))!.AsObject();
        body.Should().ContainKeys("@odata.context", "@odata.etag", "Id", "Version");
        body["Balance"] = 42;

        var response = await PatchAsync(host, "/odata/Accounts(1)", body.ToJsonString(), ifMatch: read.Headers.ETag!.ToString());

        // The body of a read goes back as it is: its key, its token and its control annotations are ignored, and
        // If-Match alone is the check.
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var account = await AccountAsync(host, 1);
        account.Balance.Should().Be(42);
        account.Name.Should().Be("First");
        account.Version.Should().NotBe(Models.LedgerSeed.FirstVersion, "the update hook stamps a new token");
        response.Headers.ETag!.ToString().Should().NotBe(read.Headers.ETag!.ToString());
    }

    [Fact]
    public async Task Stale_token_in_body_is_ignored_and_if_match_decides()
    {
        await using var host = await LedgerHost.StartAsync();
        var etag = await ETagOfAsync(host, "/odata/Accounts(1)");

        var response = await PatchAsync(
            host,
            "/odata/Accounts(1)",
            """{"Version":"33333333-3333-3333-3333-333333333333","Balance":20}""",
            ifMatch: etag);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var account = await AccountAsync(host, 1);
        account.Balance.Should().Be(20);
        account.Version.Should().NotBe(new Guid("33333333-3333-3333-3333-333333333333"))
            .And.NotBe(Models.LedgerSeed.FirstVersion);
    }

    [Fact]
    public async Task Ignored_values_are_not_read_on_update()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await PatchAsync(host, "/odata/Accounts(1)", """{"Id":"one","Version":null,"Balance":21}""");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await AccountAsync(host, 1)).Balance.Should().Be(21);
    }

    [Fact]
    public async Task Generated_and_read_only_properties_in_body_are_ignored()
    {
        await using var host = await LedgerHost.StartAsync();

        var memo = await PatchAsync(host, "/odata/Memos(1)", """{"Revision":5,"Text":"changed"}""");
        var branch = await PatchAsync(host, "/odata/Branches(1)", """{"Region":"South","Name":"Renamed"}""");

        memo.StatusCode.Should().Be(HttpStatusCode.NoContent);
        branch.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await host.InScopeAsync(c => c.Memos.AsNoTracking().SingleAsync(m => m.Id == 1, Ct))).Text.Should().Be("changed");
        var saved = await host.InScopeAsync(c => c.Branches.AsNoTracking().SingleAsync(b => b.Id == 1, Ct));
        saved.Name.Should().Be("Renamed");
        saved.Region.Should().Be("North");
    }

    [Fact]
    public async Task Alternate_key_in_the_body_is_refused_as_part_of_the_key()
    {
        await using var host = await SalesHost.StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Patch, "/odata/Customers(1)") { Content = Body("""{"Name":"Other"}""") };

        var response = await host.Client.SendAsync(request, Ct);

        // The EDM key is the primary key, so an alternate key is no part of it: the body's value reaches the core,
        // which refuses to change any key.
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Contain("it is part of the key");
    }

    [Fact]
    public async Task Database_default_and_update_only_generated_values_are_ignored_on_update()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await PatchAsync(host, "/odata/Memos(1)", """{"Text":"changed","Priority":7,"Stamped":"2020-01-02T03:04:05Z"}""");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var memo = await host.InScopeAsync(c => c.Memos.AsNoTracking().SingleAsync(m => m.Id == 1, Ct));
        memo.Text.Should().Be("changed");
        memo.Priority.Should().Be(3, "the seeded row took the database default, and the update ignores the value");
        memo.Stamped.Should().BeNull();
    }

    [Fact]
    public async Task Odata_bind_in_body_is_400()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await PatchAsync(host, "/odata/Postings(1)", """{"Account@odata.bind":"Accounts(1)"}""");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().EndWith("(deep updates and @odata.bind are not supported).");
    }

    [Fact]
    public async Task Empty_body_touches_the_row()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await PatchAsync(host, "/odata/Accounts(1)", "{}");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var account = await AccountAsync(host, 1);
        account.Version.Should().NotBe(Models.LedgerSeed.FirstVersion);
        account.Name.Should().Be("First");
        account.Balance.Should().Be(10);
    }

    [Fact]
    public async Task Null_for_non_nullable_is_400()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await PatchAsync(host, "/odata/Accounts(1)", """{"Name":null}""");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Be("The property 'Name' cannot be null.");
    }

    [Fact]
    public async Task Navigation_in_body_is_400()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await PatchAsync(host, "/odata/Accounts(1)", """{"Postings":[]}""");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Be(
            "The body gives 'Postings', which is a navigation or nested resource; set the foreign key instead (deep updates and @odata.bind are not supported).");
    }

    [Fact]
    public async Task Missing_content_type_is_415()
    {
        await using var host = await LedgerHost.StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Patch, "/odata/Accounts(1)")
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes("""{"Balance":20}""")),
        };

        var response = await host.Client.SendAsync(request, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.UnsupportedMediaType);
        (await AccountAsync(host, 1)).Balance.Should().Be(10);
    }

    [Fact]
    public async Task Validation_hook_rejects_the_update()
    {
        await using var shop = await ShopFactory.StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Patch, "/odata/Products(1)") { Content = Body("""{"Price":-1}""") };

        var response = await shop.Client().SendAsync(request, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Be("The price cannot be negative.");
        (await ProductPriceAsync(shop, 1)).Should().Be(10.0);
    }

    [Fact]
    public async Task Patch_of_another_tenants_product_is_404()
    {
        await using var shop = await ShopFactory.StartAsync();

        // Product 3 belongs to tenant 2.
        using var request = new HttpRequestMessage(HttpMethod.Patch, "/odata/Products(3)") { Content = Body("""{"Price":1}""") };

        var response = await shop.Client().SendAsync(request, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ErrorOf(response)).Message.Should().Be("There is no Products with key 3.");
        (await ProductPriceAsync(shop, 3)).Should().Be(30.0);
    }

    [Fact]
    public async Task Patch_of_another_tenants_supplier_is_404()
    {
        // The tenant filter is written for ITenantOwned, so it hides tenant 1's supplier from tenant 2 on a write too.
        await using var shop = await ShopFactory.StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Patch, "/odata/Suppliers('A%2FB')") { Content = Body("""{"Name":"Taken"}""") };

        var response = await shop.Client(tenant: "2").SendAsync(request, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ErrorOf(response)).Message.Should().Be("There is no Suppliers with key A/B.");
        (await SupplierAsync(shop, "A/B")).Name.Should().Be("Slash Supplies");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task Patch_cannot_change_the_tenant_of_a_product(int tenantId)
    {
        await using var shop = await ShopFactory.StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Patch, "/odata/Products(1)") { Content = Body($$"""{"TenantId":{{tenantId}}}""") };

        var response = await shop.Client().SendAsync(request, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Be("The tenant of a product cannot be changed.");
        await using var scope = shop.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<ShopContext>().Products.AsNoTracking().SingleAsync(p => p.Id == 1, Ct)).TenantId.Should().Be(1);
    }

    [Fact]
    public async Task Patch_cannot_change_the_tenant_of_a_supplier()
    {
        await using var shop = await ShopFactory.StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Patch, "/odata/Suppliers('A%2FB')") { Content = Body("""{"TenantId":0}""") };

        var response = await shop.Client().SendAsync(request, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Be("The tenant of a supplier cannot be changed.");
        (await SupplierAsync(shop, "A/B")).TenantId.Should().Be(1);
    }

    [Fact]
    public async Task Put_without_the_tenant_is_refused()
    {
        // PUT resets what the body leaves out, TenantId to 0 here, which would orphan the supplier.
        await using var shop = await ShopFactory.StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Put, "/odata/Suppliers('A%2FB')") { Content = Body("""{"Code":"A/B","Name":"Replaced"}""") };

        var response = await shop.Client().SendAsync(request, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Be("The tenant of a supplier cannot be changed.");
        (await SupplierAsync(shop, "A/B")).Name.Should().Be("Slash Supplies");
    }

    [Fact]
    public async Task Patch_that_keeps_the_tenant_is_accepted()
    {
        await using var shop = await ShopFactory.StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Patch, "/odata/Suppliers('A%2FB')") { Content = Body("""{"Name":"Kept","TenantId":1}""") };

        var response = await shop.Client().SendAsync(request, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var supplier = await SupplierAsync(shop, "A/B");
        supplier.Name.Should().Be("Kept");
        supplier.TenantId.Should().Be(1);
    }

    [Fact]
    public async Task Patch_cannot_archive_a_supplier()
    {
        await using var shop = await ShopFactory.StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Patch, "/odata/Suppliers('A%2FB')") { Content = Body("""{"Archived":true}""") };

        var response = await shop.Client().SendAsync(request, Ct);

        // Archived has no public setter, so it is read-only, and OData 4.01 §11.4.3 has its value ignored.
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        await using var scope = shop.Services.CreateAsyncScope();
        var supplier = await scope.ServiceProvider.GetRequiredService<ShopContext>().Suppliers.AsNoTracking()
            .SingleAsync(s => s.Code == "A/B", Ct);
        supplier.Archived.Should().BeFalse();
    }

    [Fact]
    public async Task Failed_read_back_after_an_update_is_204_and_logged()
    {
        await using var host = await ODataTestHost.StartAsync(
            products: p => p.AfterUpdateCommitted<MarkProductUpdateCommitted>().Filter<FailingAfterUpdateProductFilter>());
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<Models.ShopContext>();
            context.Categories.Add(new Models.Category { Id = 1, Name = "Tools" });
            context.Products.Add(new Models.Product { Id = 1, Name = "Chisel", Price = 5, CategoryId = 1 });
            await context.SaveChangesAsync(Ct);
        }

        using var request = new HttpRequestMessage(HttpMethod.Patch, "/odata/Products(1)") { Content = Body("""{"Price":6}""") };
        request.Headers.TryAddWithoutValidation("Prefer", "return=representation").Should().BeTrue();

        var response = await host.Client.SendAsync(request, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        response.Headers.Contains("Preference-Applied").Should().BeFalse();
        (await response.Content.ReadAsByteArrayAsync(Ct)).Should().BeEmpty();
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<Models.ShopContext>();
            (await context.Products.AsNoTracking().SingleAsync(p => p.Id == 1, Ct)).Price.Should().Be(6);
        }

        host.Logs.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Exception is InvalidOperationException
            && e.Message.Contains("update of Products", StringComparison.Ordinal));
        host.Logs.Entries.Should().NotContain(e => e.Level >= LogLevel.Error);
    }

    private static StringContent Body(string json) => new(json, Encoding.UTF8, "application/json");

    private static async Task<HttpResponseMessage> PatchAsync(LedgerHost host, string url, string json, string? ifMatch = null, string? prefer = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Patch, url) { Content = Body(json) };
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch).Should().BeTrue();
        }

        if (prefer is not null)
        {
            request.Headers.TryAddWithoutValidation("Prefer", prefer).Should().BeTrue();
        }

        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<string> ETagOfAsync(LedgerHost host, string url)
    {
        var response = await host.Client.GetAsync(url, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return response.Headers.ETag!.ToString();
    }

    private static Task<Models.Account> AccountAsync(LedgerHost host, int id)
        => host.InScopeAsync(c => c.Accounts.AsNoTracking().SingleAsync(a => a.Id == id, Ct));

    private static async Task<double> ProductPriceAsync(ShopFactory shop, int id)
    {
        await using var scope = shop.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ShopContext>();
        return await context.Products.AsNoTracking().Where(p => p.Id == id).Select(p => p.Price).SingleAsync(Ct);
    }

    private static async Task<Supplier> SupplierAsync(ShopFactory shop, string code)
    {
        await using var scope = shop.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ShopContext>().Suppliers.AsNoTracking().SingleAsync(s => s.Code == code, Ct);
    }

    private static async Task<JsonDocument> Json(HttpResponseMessage response)
        => JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));

    private static async Task<(string? Code, string? Message)> ErrorOf(HttpResponseMessage response)
    {
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
        using var json = await Json(response);
        var error = json.RootElement.GetProperty("error");
        return (error.GetProperty("code").GetString(), error.GetProperty("message").GetString());
    }
}
