using System.Net;
using System.Text;
using System.Text.Json;
using LittleMonkeyGene.OData.Tests.Models;
using LittleMonkeyGene.OData.Tests.Models.Sales;
using LittleMonkeyGene.OData.Tests.OpenApi;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.OData.Tests.Http;

/// <summary>
/// A function bound to a product whose result is a value, so that it is not composable and takes no paging option.
/// </summary>
public sealed class Rank : IBoundFunction<Product, NoArgs, int>
{
    public int Invoke(Product entity, NoArgs args, FunctionContext context) => 1;
}

/// <summary>
/// Pins which refusal wins when a request has several problems. Each row's letter is in its test's name, so that a
/// change to the order of the checks names the rows it changes. Rows A–D, F, G, I–K and M–O give the answers of the
/// order in which the path, the method, the query-option rules, the parsed <c>$filter</c> and its depth, the other parsed
/// options and the host's values callback are checked since the query-option rules became one table. Rows V–Z pin the
/// depth bands since the top-level <c>$filter</c> is measured on its parsed expression, as a nested one is. Rows AI–AP pin
/// a system option sent without its <c>$</c>: the refusal, which comes before every other query-option rule (AI, AJ, AK, AP);
/// the requests that ignore it, <c>$metadata</c>, the service document and <c>$openapi</c> (AL, AM, AO); and ODataLib's own
/// message when the option is inside an <c>$expand</c> (AN).
/// </summary>
public sealed class RefusalOrderTests
{
    private const string Depth = "The $filter is nested deeper than 32 levels.";

    private const string Navigations = "The path has 2 navigations; at most 1 are allowed (ODataOptions.MaxPathNavigations).";

    private const string NoDollarTop = "The query option 'top' needs a '$': system query options are written '$top'.";

    private const string ExpandStar = "$expand: '$expand=*' is not supported; name each navigation to expand.";

    private static readonly OperationEntry[] BoundEntries =
    [
        new OperationEntry<NoArgs>("Similar", typeof(Similar), typeof(Product), [], [], false, _ => NoArgs.Value),
        new OperationEntry<NoArgs>("Rank", typeof(Rank), typeof(Product), [], [], false, _ => NoArgs.Value),
    ];

    // Thirty-three levels of operator nesting, one more than MaxFilterDepth allows.
    private static readonly string Deep33 = Nested(33);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Row_A_malformed_top_on_an_entity_is_applies_to_collections_only_not_the_parse_message()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Products(1)?$top=x", Ct);

        await RefusedAsync(response, HttpStatusCode.BadRequest, "BadRequest", "The query option '$top' applies to collections only.");
    }

    [Fact]
    public async Task Row_B_unknown_orderby_property_on_a_count_is_does_not_apply_to_count_not_the_bind_message()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Products/$count?$orderby=Nope", Ct);

        await RefusedAsync(response, HttpStatusCode.BadRequest, "BadRequest", "The query option '$orderby' does not apply to $count.");
    }

    [Fact]
    public async Task Row_C_malformed_filter_on_a_patch_is_not_supported_on_patch_not_the_parse_message()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await Send(host.Client, "PATCH", "/odata/Products(1)?$filter=Id eq", "{}");

        await RefusedAsync(response, HttpStatusCode.BadRequest, "BadRequest", "The query option '$filter' is not supported on PATCH.");
    }

    [Fact]
    public async Task Row_D_malformed_top_on_a_delete_of_a_set_is_the_405_not_the_parse_message()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await Send(host.Client, "DELETE", "/odata/Products?$top=x");

        await RefusedAsync(response, HttpStatusCode.MethodNotAllowed, "MethodNotAllowed", "The entity set 'Products' supports GET, POST only.", allow: "GET, POST");
    }

    [Fact]
    public async Task Row_E_select_on_a_delete_of_a_set_is_the_405()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await Send(host.Client, "DELETE", "/odata/Products?$select=Name");

        await RefusedAsync(response, HttpStatusCode.MethodNotAllowed, "MethodNotAllowed", "The entity set 'Products' supports GET, POST only.", allow: "GET, POST");
    }

    [Fact]
    public async Task Row_F_malformed_filter_on_a_post_to_a_function_is_the_405_not_the_parse_message()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await Send(shop.Client(), "POST", "/odata/PriceCount(minPrice=10)?$filter=bad", "{}");

        await RefusedAsync(response, HttpStatusCode.MethodNotAllowed, "MethodNotAllowed", "The function PriceCount answers GET only.", allow: "GET");
    }

    // The deep filter the rows below pair with another problem is refused on its own, so that each of those rows tests
    // which refusal wins.
    [Fact]
    public async Task Deep_filter_alone_is_the_depth_message()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Products?$filter=" + Uri.EscapeDataString(Deep33), Ct);

        await RefusedAsync(response, HttpStatusCode.BadRequest, "BadRequest", Depth);
    }

    [Fact]
    public async Task Row_G_deep_filter_with_expand_star_is_the_expand_star_message_not_the_depth_message()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Products?$filter=" + Uri.EscapeDataString(Deep33) + "&$expand=*", Ct);

        await RefusedAsync(response, HttpStatusCode.BadRequest, "BadRequest", ExpandStar);
    }

    [Fact]
    public async Task Row_H_expand_star_with_an_empty_orderby_is_the_expand_star_message()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Products?$expand=*&$orderby=", Ct);

        await RefusedAsync(response, HttpStatusCode.BadRequest, "BadRequest", ExpandStar);
    }

    [Fact]
    public async Task Row_I_search_beats_a_throwing_values_callback()
    {
        await using var host = await ThrowingHostAsync();

        var response = await host.Client.GetAsync("/odata/Products?$search=x", Ct);

        await RefusedAsync(response, HttpStatusCode.BadRequest, "BadRequest", "The query option '$search' is not supported.");
    }

    [Fact]
    public async Task Row_J_select_on_a_patch_beats_a_throwing_values_callback()
    {
        await using var host = await ThrowingHostAsync();

        var response = await Send(host.Client, "PATCH", "/odata/Products(1)?$select=Name", "{}");

        await RefusedAsync(response, HttpStatusCode.BadRequest, "BadRequest", "The query option '$select' is not supported on PATCH.");
    }

    [Fact]
    public async Task Row_K_the_405_of_a_put_on_a_function_beats_a_throwing_values_callback()
    {
        await using var host = await ThrowingHostAsync();

        var response = await Send(host.Client, "PUT", "/odata/Shelves()", "{}");

        await RefusedAsync(response, HttpStatusCode.MethodNotAllowed, "MethodNotAllowed", "The function Shelves answers GET only.", allow: "GET");
    }

    [Fact]
    public async Task Row_L_path_over_the_navigation_limit_with_search_is_the_navigation_message()
    {
        await using var host = await NavigationHostAsync();

        var response = await host.Client.GetAsync("/odata/Categories(1)/Products(1)/Category?$search=x", Ct);

        await RefusedAsync(response, HttpStatusCode.BadRequest, "BadRequest", "The path has 2 navigations; at most 1 are allowed (ODataOptions.MaxPathNavigations).");
    }

    [Fact]
    public async Task Row_M_path_over_the_navigation_limit_with_a_malformed_top_is_the_navigation_message()
    {
        await using var host = await NavigationHostAsync();

        var response = await host.Client.GetAsync("/odata/Categories(1)/Products(1)/Category?$top=x", Ct);

        await RefusedAsync(response, HttpStatusCode.BadRequest, "BadRequest", "The path has 2 navigations; at most 1 are allowed (ODataOptions.MaxPathNavigations).");
    }

    [Fact]
    public async Task Row_N_deep_filter_on_an_entity_is_applies_to_collections_only_not_the_depth_message()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Products(1)?$filter=" + Uri.EscapeDataString(Deep33), Ct);

        await RefusedAsync(response, HttpStatusCode.BadRequest, "BadRequest", "The query option '$filter' applies to collections only.");
    }

    [Fact]
    public async Task Row_O_deep_filter_on_a_patch_is_not_supported_on_patch_not_the_depth_message()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await Send(host.Client, "PATCH", "/odata/Products(1)?$filter=" + Uri.EscapeDataString(Deep33), "{}");

        await RefusedAsync(response, HttpStatusCode.BadRequest, "BadRequest", "The query option '$filter' is not supported on PATCH.");
    }

    [Fact]
    public async Task Row_P_expand_star_on_an_entity_with_top_is_the_expand_star_message()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Products(1)?$top=1&$expand=*", Ct);

        await RefusedAsync(response, HttpStatusCode.BadRequest, "BadRequest", ExpandStar);
    }

    [Fact]
    public async Task Row_Q_expand_star_on_a_function_is_the_function_result_message()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync("/odata/PriceCount(minPrice=10)?$expand=*", Ct);

        await RefusedAsync(response, HttpStatusCode.BadRequest, "BadRequest", "$expand cannot be applied to the result of PriceCount.");
    }

    [Fact]
    public async Task Row_R_count_after_a_key_is_the_odata_lib_404()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Products(1)/$count", Ct);

        await RefusedAsync(response, HttpStatusCode.NotFound, "NotFound", "The request URI is not valid. $count cannot be applied to the segment 'Products' since $count can only follow an entity set, a collection navigation property, a structural property of collection type, an operation returning collection type or an operation import returning collection type.");
    }

    [Fact]
    public async Task Row_S_patch_on_a_nested_only_set_is_the_unknown_segment_404()
    {
        await using var host = await NestedOnlyHostAsync();

        var response = await Send(host.Client, "PATCH", "/odata/OrderLines(1)", """{"Quantity":9}""");

        await RefusedAsync(response, HttpStatusCode.NotFound, "NotFound", "Resource not found for the segment 'OrderLines'.");
    }

    [Fact]
    public async Task Row_T_metadata_ignores_a_malformed_filter()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/$metadata?$filter=bad", Ct);
        var plain = await host.Client.GetAsync("/odata/$metadata", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/xml");
        (await response.Content.ReadAsByteArrayAsync(Ct)).Should().Equal(await plain.Content.ReadAsByteArrayAsync(Ct));
    }

    [Fact]
    public async Task Row_U_service_document_ignores_a_malformed_filter()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync("/odata?$filter=bad", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(Ct)).Should().Be(
            """{"@odata.context":"http://localhost/odata/$metadata","value":[{"name":"Categories","kind":"EntitySet","url":"Categories"},{"name":"Products","kind":"EntitySet","url":"Products"}]}""");
    }

    // A chain of not counts one level per operator, so the depth limit refuses it from the 33rd not on, before the
    // node limit, which the translator checks later, could.
    [Fact]
    public async Task Row_V_forty_nots_are_the_depth_message()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync(NotChain(40), Ct);

        await RefusedAsync(response, HttpStatusCode.BadRequest, "BadRequest", Depth);
    }

    [Fact]
    public async Task Row_W_two_hundred_and_twenty_nots_are_the_depth_message()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync(NotChain(220), Ct);

        await RefusedAsync(response, HttpStatusCode.BadRequest, "BadRequest", Depth);
    }

    [Fact]
    public async Task Row_X_two_hundred_and_seventy_nots_are_the_depth_message()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync(NotChain(270), Ct);

        await RefusedAsync(response, HttpStatusCode.BadRequest, "BadRequest", Depth);
    }

    [Fact]
    public async Task Row_V_edge_32_nots_are_still_read()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync(NotChain(32), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // 675 nots are the longest chain under the default MaxUrlLength; 676 are the URL message.
    [Theory]
    [InlineData(33)]
    [InlineData(196)]
    [InlineData(197)]
    [InlineData(248)]
    [InlineData(249)]
    [InlineData(675)]
    public async Task Row_V_to_X_edges_from_33_nots_on_are_the_depth_message(int count)
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync(NotChain(count), Ct);

        await RefusedAsync(response, HttpStatusCode.BadRequest, "BadRequest", Depth);
    }

    [Fact]
    public async Task Row_Y_forty_levels_of_redundant_parentheses_are_read()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync(Parenthesized(40), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // Past MaxUrlLength, ODataLib's own limit of 800 recursion steps, one per not, ends the band of the depth message.
    [Theory]
    [InlineData(784, Depth)]
    [InlineData(785, "Recursion depth exceeded allowed limit.")]
    public async Task Row_X_edge_of_odata_libs_own_limit_on_a_not_chain(int count, string message)
    {
        await using var host = await ODataTestHost.StartAsync(configure: o => o.MaxUrlLength = 8192);

        var response = await host.Client.GetAsync(NotChain(count), Ct);

        await RefusedAsync(response, HttpStatusCode.BadRequest, "BadRequest", message);
    }

    [Fact]
    public async Task Row_Y_edge_99_levels_of_redundant_parentheses_are_read()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync(Parenthesized(99), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Row_Y_edge_100_levels_of_redundant_parentheses_are_odata_libs_own_message()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync(Parenthesized(100), Ct);

        await RefusedAsync(response, HttpStatusCode.BadRequest, "BadRequest", "Recursion depth exceeded allowed limit.");
    }

    [Fact]
    public async Task Row_Z_deep_filter_on_an_unknown_property_is_the_bind_message_not_the_depth_message()
    {
        await using var host = await ODataTestHost.StartAsync();
        var filter = Deep33.Replace("Id gt 0)", "Nope gt 0)", StringComparison.Ordinal);

        var response = await host.Client.GetAsync("/odata/Products?$filter=" + Uri.EscapeDataString(filter), Ct);

        await RefusedAsync(response, HttpStatusCode.BadRequest, "BadRequest", "Could not find a property named 'Nope' on type 'LittleMonkeyGene.OData.Tests.Models.Product'.");
    }

    // A 405 is answered before the navigation limit, as before the query-option rules became one table.
    [Fact]
    public async Task Row_AA_post_past_the_navigation_limit_is_the_405_not_the_navigation_message()
    {
        await using var host = await NavigationHostAsync();

        var response = await Send(host.Client, "POST", "/odata/Categories(1)/Products(1)/Category", "{}");

        await RefusedAsync(response, HttpStatusCode.MethodNotAllowed, "MethodNotAllowed", "The path 'Category' supports GET only.", allow: "GET");
    }

    [Fact]
    public async Task Row_AB_post_to_a_bound_function_past_the_navigation_limit_is_the_405_not_the_navigation_message()
    {
        await using var host = await NavigationHostAsync(bound: true);

        var response = await Send(host.Client, "POST", "/odata/Categories(1)/Products(1)/Category/Products(2)/Similar()", "{}");

        await RefusedAsync(response, HttpStatusCode.MethodNotAllowed, "MethodNotAllowed", "The function Similar answers GET only.", allow: "GET");
    }

    // Path-level refusals before option-level: the navigation limit beats the $expand forms and the $filter depth.
    [Fact]
    public async Task Row_AC_path_over_the_navigation_limit_with_expand_star_is_the_navigation_message()
    {
        await using var host = await NavigationHostAsync();

        var response = await host.Client.GetAsync("/odata/Categories(1)/Products(1)/Category?$expand=*", Ct);

        await RefusedAsync(response, HttpStatusCode.BadRequest, "BadRequest", Navigations);
    }

    [Fact]
    public async Task Row_AD_path_over_the_navigation_limit_with_a_deep_filter_is_the_navigation_message()
    {
        await using var host = await NavigationHostAsync();

        var response = await host.Client.GetAsync("/odata/Categories(1)/Products(1)/Category?$filter=" + Uri.EscapeDataString(Deep33), Ct);

        await RefusedAsync(response, HttpStatusCode.BadRequest, "BadRequest", Navigations);
    }

    // Path-level refusals before option-level: the navigation limit beats the function-result rule.
    [Fact]
    public async Task Row_AG_function_past_the_navigation_limit_with_an_option_its_result_does_not_take_is_the_navigation_message()
    {
        await using var host = await NavigationHostAsync(bound: true);

        var response = await host.Client.GetAsync("/odata/Categories(1)/Products(1)/Category/Products(2)/Rank()?$top=1", Ct);

        await RefusedAsync(response, HttpStatusCode.BadRequest, "BadRequest", "The path has 3 navigations; at most 1 are allowed (ODataOptions.MaxPathNavigations).");
    }

    // Path-level refusals before option-level: a 405 beats the $expand forms and the $filter depth.
    [Fact]
    public async Task Row_AE_get_of_an_action_with_expand_star_is_the_405()
    {
        await using var host = await ODataTestHost.StartAsync(
            model: m => m.Action<Touch, NoArgs, NoResult>("Touch"),
            operations: [new OperationEntry<NoArgs>("Touch", typeof(Touch), null, [], [], false, _ => NoArgs.Value)],
            services: s => s.AddScoped<Touch>());

        var response = await host.Client.GetAsync("/odata/Touch?$expand=*", Ct);

        await RefusedAsync(response, HttpStatusCode.MethodNotAllowed, "MethodNotAllowed", "The action Touch answers POST only.", allow: "POST");
    }

    [Fact]
    public async Task Row_AF_delete_of_a_set_with_a_deep_filter_is_the_405()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await Send(host.Client, "DELETE", "/odata/Products?$filter=" + Uri.EscapeDataString(Deep33));

        await RefusedAsync(response, HttpStatusCode.MethodNotAllowed, "MethodNotAllowed", "The entity set 'Products' supports GET, POST only.", allow: "GET, POST");
    }

    // A flat chain of `or` binds to the left and FilterDepth measures it as one level, so only MaxFilterNodes (200) refuses it.
    [Fact]
    public async Task Row_AH_flat_or_chain_of_more_than_200_nodes_is_the_node_limit_message()
    {
        await using var host = await ODataTestHost.StartAsync();
        var chain = string.Join(" or ", Enumerable.Range(1, 120).Select(i => $"Id eq {i}"));

        var response = await host.Client.GetAsync("/odata/Products?$filter=" + Uri.EscapeDataString(chain), Ct);

        await RefusedAsync(response, HttpStatusCode.BadRequest, "BadRequest", "$filter: the expression has more than 200 nodes.");
    }

    [Fact]
    public async Task Row_AI_top_without_its_dollar_on_a_set_is_the_no_dollar_message()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Products?top=1", Ct);

        await RefusedAsync(response, HttpStatusCode.BadRequest, "BadRequest", NoDollarTop);
    }

    [Fact]
    public async Task Row_AJ_top_without_its_dollar_on_an_entity_is_the_no_dollar_message_not_applies_to_collections_only()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Products(1)?top=1", Ct);

        await RefusedAsync(response, HttpStatusCode.BadRequest, "BadRequest", NoDollarTop);
    }

    [Fact]
    public async Task Row_AK_select_without_its_dollar_on_a_patch_beats_the_404_and_a_throwing_values_callback()
    {
        await using var host = await ThrowingHostAsync();

        var response = await Send(host.Client, "PATCH", "/odata/Products(1)?select=Name", "{}");

        await RefusedAsync(response, HttpStatusCode.BadRequest, "BadRequest", "The query option 'select' needs a '$': system query options are written '$select'.");
    }

    [Fact]
    public async Task Row_AL_metadata_ignores_top_without_its_dollar()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/$metadata?top=1", Ct);
        var plain = await host.Client.GetAsync("/odata/$metadata", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/xml");
        (await response.Content.ReadAsByteArrayAsync(Ct)).Should().Equal(await plain.Content.ReadAsByteArrayAsync(Ct));
    }

    [Fact]
    public async Task Row_AM_service_document_ignores_top_without_its_dollar()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync("/odata?top=1", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Row_AN_top_without_its_dollar_inside_an_expand_is_odata_libs_term_message()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Products?$expand=Category(top=1)", Ct);

        await RefusedAsync(response, HttpStatusCode.BadRequest, "BadRequest", "Term '(top=1)' is not valid in a $select or $expand expression.");
    }

    [Fact]
    public async Task Row_AO_openapi_ignores_top_without_its_dollar()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/$openapi?top=1", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Row_AP_top_without_its_dollar_beside_a_dollar_top_is_the_no_dollar_message()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Products?top=1&$top=2", Ct);

        await RefusedAsync(response, HttpStatusCode.BadRequest, "BadRequest", NoDollarTop);
    }

    private static string Nested(int levels)
        => levels == 0 ? "Id gt 0" : $"Id gt 0 and ({Nested(levels - 1)})";

    private static string Parenthesized(int levels)
        => "/odata/Products?$filter=" + Uri.EscapeDataString(new string('(', levels) + "Id eq 1" + new string(')', levels));

    private static string NotChain(int count)
        => "/odata/Products?$filter=" + Uri.EscapeDataString(string.Concat(Enumerable.Repeat("not ", count)) + "(Id eq 1)");

    private static Task<HttpResponseMessage> Send(HttpClient client, string method, string url, string? body = null)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        return client.SendAsync(request, Ct);
    }

    private static async Task RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code, string message, string? allow = null)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var error = json.RootElement.GetProperty("error");
        response.StatusCode.Should().Be(status);
        error.GetProperty("code").GetString().Should().Be(code);
        error.GetProperty("message").GetString().Should().Be(message);
        if (allow is null)
        {
            response.Content.Headers.Allow.Should().BeEmpty();
        }
        else
        {
            string.Join(", ", response.Content.Headers.Allow).Should().Be(allow);
        }
    }

    // The host's values callback refuses every request, so that a request it answers has got past every check that runs
    // before the callback, and a refusal it does not answer was made before the callback ran.
    private static Task<ODataTestHost> ThrowingHostAsync()
        => ODataTestHost.StartAsync(
            model: m => m.Function<Shelves, NoArgs, IReadOnlyList<Category>>("Shelves"),
            values: (_, _) => throw new ODataBadRequestException("The callback refused."),
            operations: [new OperationEntry<NoArgs>("Shelves", typeof(Shelves), null, [], [], false, _ => NoArgs.Value)],
            services: s => s.AddScoped<Shelves>());

    // With bound, a composable function and a value function bound to a product, so that a path can end in either past
    // the limit.
    private static Task<ODataTestHost> NavigationHostAsync(bool bound = false)
        => ODataTestHost.StartAsync(
            model: m =>
            {
                m.Reference<Product, Category>("Category", p => p.Category)
                    .Collection<Category, Product>("Products", c => c.Products);
                if (bound)
                {
                    m.BoundFunction<Similar, Product, NoArgs, IQueryable<Product>>("Similar")
                        .BoundFunction<Rank, Product, NoArgs, int>("Rank");
                }
            },
            configure: o => o.MaxPathNavigations = 1,
            operations: bound ? BoundEntries : null,
            services: bound ? s => s.AddScoped<Similar>().AddScoped<Rank>() : null);

    private static Task<SalesHost> NestedOnlyHostAsync()
        => SalesHost.StartAsync(
            model: m => m.Configure(static r => new ApiConfiguration<SalesContext>(r).NestedOnly(db => db.OrderLines)),
            linesAtRoot: true);
}
