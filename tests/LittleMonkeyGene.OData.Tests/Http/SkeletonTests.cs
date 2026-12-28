using System.Net;
using System.Security.Claims;
using System.Text.Json;
using LittleMonkeyGene.OData.Tests.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene.OData.Tests.Http;

public sealed class SkeletonTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Service_document_lists_every_set()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync("/odata", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        json.RootElement.GetProperty("value").EnumerateArray().Select(e => e.GetProperty("name").GetString())
            .Should().Equal("Categories", "Products");
        json.RootElement.GetProperty("@odata.context").GetString().Should().EndWith("/odata/$metadata");
    }

    [Fact]
    public async Task Metadata_is_csdl_xml()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/$metadata", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/xml");
        (await response.Content.ReadAsStringAsync(Ct)).Should().Contain("<EntitySet Name=\"Products\"");
    }

    [Fact]
    public async Task Unknown_set_is_404_with_odata_error()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Nope", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ErrorOf(response)).Code.Should().NotBeNullOrEmpty();
    }

    [Theory]
    [InlineData("/odata/Products(1)/Name", "Name")]
    [InlineData("/odata/Products/$ref", "$ref")]
    [InlineData("/odata/Products(1)/Name/$value", "Name")]
    public async Task Unsupported_segment_is_400_naming_it(string url, string segment)
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync(url, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Contain(segment);
    }

    [Fact]
    public async Task Url_over_the_limit_is_400()
    {
        await using var host = await ODataTestHost.StartAsync();
        var filter = "Name eq '" + new string('a', 5000) + "'";

        var response = await host.Client.GetAsync("/odata/Products?$filter=" + Uri.EscapeDataString(filter), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Contain("4096");
    }

    [Fact]
    public async Task Filter_over_the_depth_limit_is_400()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Products?$filter=" + Uri.EscapeDataString(Nested(40)), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Contain("nested deeper than 32 levels");
    }

    [Theory]
    [InlineData(32, HttpStatusCode.OK)]
    [InlineData(33, HttpStatusCode.BadRequest)]
    public async Task Filter_depth_limit_boundary(int levels, HttpStatusCode status)
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Products?$filter=" + Uri.EscapeDataString(Nested(levels)), Ct);

        // 32 levels of operator nesting are read; 33 are refused by the depth check, as in a nested $expand filter.
        response.StatusCode.Should().Be(status, await response.Content.ReadAsStringAsync(Ct));
        if (status == HttpStatusCode.BadRequest)
        {
            (await ErrorOf(response)).Message.Should().Contain("nested deeper than 32 levels");
        }
    }

    // Each chain is as long as MaxUrlLength lets it be, at the top level and in a nested $expand filter. The "not" chains
    // end in a parenthesised comparison, so the depth check answers them (they are well under ODataLib's recursion limit);
    // the "and" chains answer the node limit.
    [Theory]
    [InlineData("not ", false, "(Id gt 0)", "The $filter is nested deeper than 32 levels.")]
    [InlineData("Id gt 0 and ", false, "Id gt 0", "$filter: the expression has more than 200 nodes.")]
    [InlineData("not ", true, "(Quantity gt 0)", "The $filter is nested deeper than 32 levels.")]
    [InlineData("Quantity gt 0 and ", true, "Quantity gt 0", "$filter: the expression has more than 200 nodes.")]
    public async Task Filters_as_long_as_the_url_allows_answer_in_our_words(string link, bool nested, string last, string expected)
    {
        await using var sales = await SalesHost.StartAsync();
        var (prefix, suffix) = nested
            ? ("/odata/Orders(1)?$expand=Lines($filter=", ")")
            : ("/odata/Orders?$filter=", string.Empty);
        var unit = Uri.EscapeDataString(link);
        var tail = Uri.EscapeDataString(last) + suffix;
        var count = (4096 - prefix.Length - tail.Length) / unit.Length;
        var url = prefix + string.Concat(Enumerable.Repeat(unit, count)) + tail;
        url.Length.Should().BeInRange(4096 - unit.Length + 1, 4096);

        var response = await sales.Client.GetAsync(url, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync(Ct));
        (await ErrorOf(response)).Message.Should().Be(expected);
    }

    [Fact]
    public async Task Filter_within_the_depth_limit_is_parsed()
    {
        await using var host = await ODataTestHost.StartAsync();
        var filter = new string('(', 5) + "Id eq 1" + new string(')', 5);

        var response = await host.Client.GetAsync("/odata/Products?$filter=" + Uri.EscapeDataString(filter), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Navigation_missing_from_the_api_model_is_left_out_with_a_warning()
    {
        // The host's API model registers the entities but none of their navigations, which the guard would refuse.
        await using var host = await ODataTestHost.StartAsync();

        var metadata = await host.Client.GetStringAsync("/odata/$metadata", Ct);
        var navigation = await host.Client.GetAsync("/odata/Categories(1)/Products", Ct);

        metadata.Should().NotContain("NavigationProperty");
        navigation.StatusCode.Should().Be(HttpStatusCode.NotFound);
        host.Logs.Entries.Where(e => e.Level == LogLevel.Warning).Select(e => e.Message).Should().Contain(
            [
                "OData model of ShopContext: Navigation 'Products' of entity type Category is not registered in the API model; it is left out.",
                "OData model of ShopContext: Navigation 'Category' of entity type Product is not registered in the API model; it is left out.",
            ]);
    }

    [Fact]
    public async Task Navigation_registered_in_the_api_model_is_in_the_metadata()
    {
        await using var host = await ODataTestHost.StartAsync(
            model: m => m.Collection<Category, Product>("Products", c => c.Products).Reference<Product, Category>("Category", p => p.Category));

        var metadata = await host.Client.GetStringAsync("/odata/$metadata", Ct);

        metadata.Should().Contain("<NavigationProperty Name=\"Products\"").And.Contain("<NavigationProperty Name=\"Category\"");
        host.Logs.Entries.Should().NotContain(e => e.Message.Contains("not registered in the API model"));
    }

    [Theory]
    [InlineData("/odata", "GET")]
    [InlineData("/odata/$metadata", "GET")]
    [InlineData("/odata/Products(1)", "GET", "PATCH", "PUT", "DELETE")]
    [InlineData("/odata/Products/$count", "GET")]
    [InlineData("/odata/Categories(1)/Products", "GET")]
    [InlineData("/odata/Products(1)/Category", "GET")]
    [InlineData("/odata/Products(1)/Category/Products", "GET")]
    public async Task Post_outside_an_entity_set_is_405_allowing_the_methods_of_the_path(string url, params string[] allow)
    {
        await using var host = await ODataTestHost.StartAsync(
            model: m => m.Collection<Category, Product>("Products", c => c.Products).Reference<Product, Category>("Category", p => p.Category));

        var response = await host.Client.PostAsync(url, new StringContent("{}"), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
        response.Content.Headers.Allow.Should().Equal(allow);
        (await ErrorOf(response)).Code.Should().Be("MethodNotAllowed");
    }

    [Theory]
    [InlineData("PATCH")]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    public async Task Writes_through_a_multi_hop_path_are_400(string method)
    {
        await using var host = await ODataTestHost.StartAsync(
            model: m => m.Collection<Category, Product>("Products", c => c.Products).Reference<Product, Category>("Category", p => p.Category));

        using var request = new HttpRequestMessage(new HttpMethod(method), "/odata/Categories(1)/Products(1)/Category")
        {
            Content = method == "DELETE" ? null : new StringContent("{}", System.Text.Encoding.UTF8, "application/json"),
        };
        var response = await host.Client.SendAsync(request, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var error = await ErrorOf(response);
        error.Code.Should().Be("BadRequest");
        error.Message.Should().Be("Writes through a navigation are not supported; address the entity through its own entity set.");
    }

    [Fact]
    public async Task Other_methods_are_405()
    {
        await using var host = await ODataTestHost.StartAsync();

        using var request = new HttpRequestMessage(HttpMethod.Options, "/odata/Products(1)");
        var response = await host.Client.SendAsync(request, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
    }

    [Fact]
    public async Task Host_start_fails_when_a_key_has_no_descriptor()
    {
        IReadOnlyList<EntitySetEntry> entries =
        [
            ShopOData.Entries[0],
            new EntitySetEntry<Product>(
                "Products",
                () => new Product(),
                null,
                [new PropertyEntry<Product, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v)],
                []),
        ];

        var act = async () => await ODataTestHost.StartAsync(entries: entries);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Product*'Id'*no descriptor*");
    }

    [Fact]
    public async Task Post_to_a_set_without_a_factory_is_400_naming_the_set()
    {
        await using var host = await ODataTestHost.StartAsync(entries: ShopOData.EntriesWithoutCategoryCreate);

        var response = await host.Client.PostAsync(
            "/odata/Categories",
            new StringContent("""{"Name":"Tools"}""", System.Text.Encoding.UTF8, "application/json"),
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Be(
            "Entity set 'Categories' cannot be created over OData: Category has no constructor without parameters that the generated code can call.");
        (await host.Client.GetStringAsync("/odata/Categories", Ct)).Should().Contain("\"value\":[");
    }

    [Fact]
    public async Task Set_with_only_a_factory_inserts_but_cannot_be_expanded()
    {
        IReadOnlyList<EntitySetEntry> entries =
        [
            new EntitySetEntry<Category>(
                "Categories",
                null,
                () => new Category(),
                [
                    new PropertyEntry<Category, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                    new PropertyEntry<Category, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
                ],
                [
                    new CollectionEntry<Category, Product>("Products", e => e.Products, e => e.Products),
                ]),
            ShopOData.Entries[1],
        ];
        await using var host = await ODataTestHost.StartAsync(
            model: m => m.Collection<Category, Product>("Products", c => c.Products).Reference<Product, Category>("Category", p => p.Category),
            entries: entries);

        var inserted = await host.Client.PostAsync(
            "/odata/Categories",
            new StringContent("""{"Name":"Paint"}""", System.Text.Encoding.UTF8, "application/json"),
            Ct);
        var expanded = await host.Client.GetAsync("/odata/Products?$expand=Category", Ct);

        inserted.StatusCode.Should().Be(HttpStatusCode.Created, await inserted.Content.ReadAsStringAsync(Ct));
        expanded.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(expanded)).Message.Should().Be(
            "$expand: Category cannot be expanded: it has no constructor without parameters that the generated code can call.");
    }

    [Fact]
    public async Task Navigation_registered_with_a_template_the_projection_cannot_set_is_refused_by_expand()
    {
        await using var host = await ODataTestHost.StartAsync(
            model: m => m.Collection<Category, Product>("Products", c => c.Products.Where(p => p.Price > 0)).Reference<Product, Category>("Category", p => p.Category));
        var inserted = await host.Client.PostAsync(
            "/odata/Categories",
            new StringContent("""{"Name":"Tools"}""", System.Text.Encoding.UTF8, "application/json"),
            Ct);
        inserted.StatusCode.Should().Be(HttpStatusCode.Created, await inserted.Content.ReadAsStringAsync(Ct));

        var expanded = await host.Client.GetAsync("/odata/Categories(1)?$expand=Products", Ct);
        var plain = await host.Client.GetAsync("/odata/Categories(1)/Products", Ct);

        expanded.StatusCode.Should().Be(HttpStatusCode.BadRequest, await expanded.Content.ReadAsStringAsync(Ct));
        (await ErrorOf(expanded)).Message.Should().Be(
            "$expand: Category.Products cannot be expanded: it is not registered as a property read on its parent.");
        plain.StatusCode.Should().Be(HttpStatusCode.OK, await plain.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Malformed_filter_is_400_with_the_parser_message()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Products?$filter=" + Uri.EscapeDataString("Id eq"), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().NotContain("nested deeper");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(ODataOptions.MaxPageSize + 1)]
    [InlineData(int.MaxValue)]
    public async Task Invalid_page_size_is_refused_when_mapping(int pageSize)
    {
        var act = async () => await ODataTestHost.StartAsync(configure: o => o.PageSize = pageSize);

        await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    public async Task Invalid_body_size_limit_is_refused_when_mapping(long size)
    {
        var act = async () => await ODataTestHost.StartAsync(configure: o => o.MaxBodySize = size);

        await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData(nameof(ODataOptions.MaxExpandDepth), 0)]
    [InlineData(nameof(ODataOptions.MaxExpandCount), 0)]
    [InlineData(nameof(ODataOptions.ExpandPageSize), 0)]
    [InlineData(nameof(ODataOptions.MaxExpandRows), 0)]
    [InlineData(nameof(ODataOptions.MaxEntitiesPerResponse), 99)]
    public async Task Invalid_expand_options_are_refused_when_mapping(string option, int value)
    {
        var act = async () => await ODataTestHost.StartAsync(configure: o =>
        {
            switch (option)
            {
                case nameof(ODataOptions.MaxExpandDepth):
                    o.MaxExpandDepth = value;
                    break;
                case nameof(ODataOptions.MaxExpandCount):
                    o.MaxExpandCount = value;
                    break;
                case nameof(ODataOptions.ExpandPageSize):
                    o.ExpandPageSize = value;
                    break;
                case nameof(ODataOptions.MaxExpandRows):
                    o.MaxExpandRows = value;
                    break;
                case nameof(ODataOptions.MaxEntitiesPerResponse):
                    o.MaxEntitiesPerResponse = value;
                    break;
                default:
                    throw new InvalidOperationException($"{option} is not an expand option of this test.");
            }
        });

        await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task Blank_lateral_join_provider_is_refused_when_mapping(string? provider)
    {
        var act = async () => await ODataTestHost.StartAsync(configure: o => o.LateralJoinProviders.Add(provider!));

        await act.Should().ThrowAsync<ArgumentException>().WithMessage("*LateralJoinProviders*");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Invalid_path_navigation_limit_is_refused_when_mapping(int limit)
    {
        var act = async () => await ODataTestHost.StartAsync(configure: o => o.MaxPathNavigations = limit);

        await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task Filter_with_too_many_navigations_is_400()
    {
        await using var host = await ODataTestHost.StartAsync(
            model: m => m.Reference<Product, Category>("Category", p => p.Category),
            configure: o => o.MaxFilterNavigations = 1);

        var filter = Uri.EscapeDataString("Category/Name eq 'x' or Category/Id eq 1");
        var response = await host.Client.GetAsync("/odata/Products?$filter=" + filter, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Contain("more than 1 navigations");
    }

    [Fact]
    public void Default_body_size_limit_is_one_mebibyte()
        => new ODataOptions().MaxBodySize.Should().Be(1024 * 1024);

    [Fact]
    public async Task Largest_page_size_is_accepted()
    {
        await using var host = await ODataTestHost.StartAsync(configure: o => o.PageSize = ODataOptions.MaxPageSize);

        var response = await host.Client.GetAsync("/odata/Products", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Missing_required_caller_value_is_500_and_logged()
    {
        await using var host = await ODataTestHost.StartAsync(model: m => m.CallerContext<Tenant, TenantContext>());

        var response = await host.Client.GetAsync("/odata/Products", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        (await ErrorOf(response)).Message.Should().NotContain(nameof(TenantContext), "server detail stays in the log");
        host.Logs.Entries.Should().Contain(e => e.Level == LogLevel.Error && e.Exception is InvalidOperationException);
    }

    [Fact]
    public async Task Callback_values_reach_caller_context_classes()
    {
        await using var host = await ODataTestHost.StartAsync(
            model: m => m.CallerContext<Tenant, TenantContext>(),
            values: (_, v) => v.With(new Tenant(2)));

        await host.Client.GetAsync("/odata/Products", Ct);

        host.LastTenant.Should().Be(2);
    }

    [Fact]
    public async Task Callback_cannot_change_the_user()
    {
        var forged = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "admin")], "forged"));
        await using var host = await ODataTestHost.StartAsync(
            model: m => m.CallerContext<ClaimsPrincipal, UserContext>(),
            values: (http, _) => http.User = forged);

        await host.Client.GetAsync("/odata/Products", Ct);

        host.LastUser.Should().NotBeNull();
        host.LastUser.Should().NotBeSameAs(forged);
        host.LastUser!.Identity!.IsAuthenticated.Should().BeFalse();
    }

    [Fact]
    public void Callback_cannot_pass_a_principal()
    {
        var values = new CallerValues<ShopContext>();

        var act = () => values.With(new ClaimsPrincipal());

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Callback_cannot_pass_two_values_of_one_type()
    {
        var values = new CallerValues<ShopContext>().With(new Tenant(1));

        var act = () => values.With(new Tenant(2));

        act.Should().Throw<InvalidOperationException>();
        values.Values.Should().Equal((typeof(Tenant), (object)new Tenant(1)));
    }

    [Fact]
    public async Task MapOData_returns_a_group_that_accepts_authorization()
    {
        await using var host = await ODataTestHost.StartAsync(requireAuthorization: true);

        var response = await host.Client.GetAsync("/odata/$metadata", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("//")]
    public void MapOData_refuses_a_prefix_without_a_segment(string onlySlashes)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Services.AddOData<ShopContext>(() => ShopOData.Entries);
        using var app = builder.Build();

        var act = () => app.MapOData<ShopContext>(onlySlashes);

        act.Should().Throw<ArgumentException>().WithParameterName("prefix");
    }

    private static string Nested(int levels)
        => levels == 0 ? "Id gt 0" : $"Id gt 0 and ({Nested(levels - 1)})";

    private static async Task<JsonDocument> Json(HttpResponseMessage response)
        => await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);

    private static async Task<(string? Code, string? Message)> ErrorOf(HttpResponseMessage response)
    {
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
        using var json = await Json(response);
        var error = json.RootElement.GetProperty("error");
        return (error.GetProperty("code").GetString(), error.GetProperty("message").GetString());
    }
}
