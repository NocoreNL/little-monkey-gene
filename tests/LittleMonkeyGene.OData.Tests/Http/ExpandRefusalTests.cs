using System.Net;
using System.Text;
using System.Text.Json;

namespace LittleMonkeyGene.OData.Tests.Http;

/// <summary>
/// What <c>$expand</c> refuses, and the limits it keeps: every refusal is <c>400</c> with a message that names the
/// option, type, property or path, and is given before any SQL runs.
/// </summary>
public sealed class ExpandRefusalTests
{
    private const string OrderLineType = "LittleMonkeyGene.OData.Tests.Models.Sales.OrderLine";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Levels_is_refused()
        => await RefusedAsync("Orders(1)?$expand=Lines($levels=2)", "$levels");

    [Fact]
    public async Task Levels_max_is_refused()
        => await RefusedAsync("Orders(1)?$expand=Lines($levels=max)", "$levels");

    [Fact]
    public async Task Star_is_refused()
        => await RefusedAsync("Orders(1)?$expand=*", "$expand=*");

    [Fact]
    public async Task Star_after_a_comma_is_refused()
        => await RefusedAsync("Orders(1)?$expand=Lines,*", "$expand=*");

    [Fact]
    public async Task Star_in_a_nested_expand_is_refused()
        => await RefusedAsync("Orders(1)?$expand=Lines($expand=*)", "$expand=*");

    [Fact]
    public async Task Star_in_a_nested_select_is_not_an_expand_star()
    {
        await using var host = await SalesHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Orders(1)?$expand=Lines($select=*)", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Star_inside_a_nested_filter_literal_is_not_an_expand_star()
    {
        await using var host = await SalesHost.StartAsync();

        var filter = Uri.EscapeDataString("Warehouse eq '*'");
        var response = await host.Client.GetAsync($"/odata/Orders(1)?$expand=Lines($expand=Allocations($filter={filter}))", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Percent_encoded_star_is_refused()
        => await RefusedAsync("Orders(1)?$expand=%2A", "$expand=*");

    [Fact]
    public async Task Percent_encoded_levels_is_refused()
        => await RefusedAsync("Orders(1)?$expand=Lines(%24levels=2)", "$levels");

    [Fact]
    public async Task Levels_inside_a_nested_filter_literal_is_not_refused()
    {
        await using var host = await SalesHost.StartAsync();

        var filter = Uri.EscapeDataString("Order/Number eq '$levels=2'");
        var response = await host.Client.GetAsync($"/odata/Orders(1)?$expand=Lines($filter={filter})", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
        json.RootElement.GetProperty("Lines").GetArrayLength().Should().Be(0, "no order has that number");
    }

    [Fact]
    public async Task Ref_is_refused()
        => await RefusedAsync("Orders(1)?$expand=Lines/$ref", "$ref");

    [Fact]
    public async Task Count_segment_in_expand_is_refused()
        => await RefusedAsync("Orders(1)?$expand=Lines/$count", "/$count");

    [Fact]
    public async Task Ref_with_a_select_is_refused_as_without_one()
    {
        var message = await RefusedAsync("Orders(1)?$select=Id&$expand=Lines/$ref", "$ref");

        message.Should().Be("$expand: 'Lines/$ref' is not supported; expand the navigation itself.");
    }

    [Fact]
    public async Task Count_segment_with_a_select_is_refused_as_without_one()
    {
        var message = await RefusedAsync("Orders(1)?$select=Id&$expand=Lines/$count", "/$count");

        message.Should().Be("$expand: 'Lines/$count' is not supported; use $count inside the expansion's options.");
    }

    [Fact]
    public async Task Ref_below_the_first_level_is_refused()
        => await RefusedAsync("Orders(1)?$expand=Lines($expand=Allocations/$ref)", "$ref");

    [Fact]
    public async Task Type_cast_in_expand_path_is_refused()
        => await RefusedAsync($"Orders(1)?$expand=Lines/{OrderLineType}", "type cast");

    [Theory]
    [InlineData("$search=bolt", "$search")]
    [InlineData("$compute=Quantity mul 2 as Double", "$compute")]
    [InlineData("$apply=aggregate(Quantity with sum as Total)", "$apply")]
    public async Task Nested_search_compute_and_apply_are_refused(string option, string name)
        => await RefusedAsync($"Orders(1)?$expand=Lines({Uri.EscapeDataString(option)})", name);

    [Fact]
    public async Task Outer_it_in_nested_filter_is_refused()
        => await RefusedAsync($"Orders(1)?$expand=Lines($filter={Uri.EscapeDataString("$it/Number eq 'A-01'")})", "$it");

    [Fact]
    public async Task Outer_it_naming_a_property_both_types_have_is_refused()
        => await RefusedAsync($"Orders(1)?$expand=Lines($filter={Uri.EscapeDataString("$it/Id eq 1")})", "$it");

    [Fact]
    public async Task Outer_it_inside_a_lambda_of_a_nested_filter_is_refused()
        => await RefusedAsync($"Orders(1)?$expand=Lines($filter={Uri.EscapeDataString("Allocations/any(a: a/Quantity gt $it/Id)")})", "$it");

    [Fact]
    public async Task Outer_it_in_nested_orderby_is_refused()
        => await RefusedAsync($"Orders(1)?$expand=Lines($orderby={Uri.EscapeDataString("$it/Id desc")})", "$it");

    [Fact]
    public async Task Outer_it_naming_a_property_only_the_outer_type_has_in_nested_orderby_is_refused()
    {
        var message = await RefusedAsync($"Orders(1)?$expand=Lines($orderby={Uri.EscapeDataString("$it/Number")})", "$it");

        message.Should().StartWith("$expand:").And.Contain("$orderby");
    }

    [Fact]
    public async Task Outer_it_through_a_reference_in_nested_orderby_is_refused()
        => await RefusedAsync($"Orders(1)?$expand=Lines($orderby={Uri.EscapeDataString("$it/Customer/Name")})", "$it");

    [Fact]
    public async Task This_in_nested_orderby_is_accepted()
    {
        await using var host = await SalesHost.StartAsync();

        var response = await host.Client.GetAsync($"/odata/Orders(1)?$expand=Lines($orderby={Uri.EscapeDataString("$this/Id desc")})", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
        json.RootElement.GetProperty("Lines").EnumerateArray().Select(l => l.GetProperty("Id").GetInt32()).Should().Equal(3, 2, 1);
    }

    [Fact]
    public async Task This_in_nested_filter_is_accepted()
    {
        await using var host = await SalesHost.StartAsync();

        var filter = Uri.EscapeDataString("$this/Quantity gt 1");
        var response = await host.Client.GetAsync($"/odata/Orders(1)?$expand=Lines($filter={filter})", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Type_without_constructor_is_refused()
    {
        await RefusedAsync("Customers(1)?$expand=Gizmos", "Gizmo");

        await using var host = await SalesHost.StartAsync();
        var plain = await host.Client.GetAsync("/odata/Customers(1)/Gizmos", Ct);
        plain.StatusCode.Should().Be(HttpStatusCode.OK, await plain.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Property_without_setter_is_refused()
    {
        await RefusedAsync("Customers(1)?$expand=Tickets", "Ticket.Revision");

        await using var host = await SalesHost.StartAsync();
        var selected = await host.Client.GetAsync("/odata/Customers(1)?$expand=Tickets($select=Subject)", Ct);
        selected.StatusCode.Should().Be(HttpStatusCode.OK, await selected.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Collection_without_setter_is_refused()
    {
        var message = await RefusedAsync("Customers(1)?$expand=Badges", "Customer.Badges");

        message.Should().Be("$expand: Customer.Badges cannot be expanded: its property Badges is not settable.");
        await PlainReadIsOkAsync("/odata/Customers(1)/Badges");
    }

    [Fact]
    public async Task Collection_that_cannot_hold_a_list_is_refused()
    {
        var message = await RefusedAsync("Customers(1)?$expand=Coupons", "Customer.Coupons");

        message.Should().Be("$expand: Customer.Coupons cannot be expanded: its property type HashSet`1 cannot hold a List`1.");
        await PlainReadIsOkAsync("/odata/Customers(1)/Coupons");
    }

    [Fact]
    public async Task Reference_without_setter_is_refused()
    {
        var message = await RefusedAsync("Coupons(1)?$expand=Customer", "Coupon.Customer");

        message.Should().Be("$expand: Coupon.Customer cannot be expanded: its property Customer is not settable.");
        await PlainReadIsOkAsync("/odata/Coupons(1)/Customer");
    }

    [Fact]
    public async Task Key_without_setter_is_refused_naming_the_key()
    {
        var message = await RefusedAsync("Customers(1)?$expand=Stamps($select=Label)", "Stamp.Id");

        message.Should().Be("$expand: Stamp cannot be expanded: its key Stamp.Id has no setter, so it cannot be projected.");
        await PlainReadIsOkAsync("/odata/Customers(1)/Stamps");
    }

    [Fact]
    public async Task Navigation_expanded_twice_is_expanded_once()
    {
        await using var host = await SalesHost.StartAsync();

        // ODataLib merges the duplicate terms into one before the translator sees the clause.
        var top = await host.Client.GetAsync("/odata/Customers(1)?$expand=Orders,Orders", Ct);
        var nested = await host.Client.GetAsync("/odata/Orders(1)?$expand=Lines($expand=Allocations,Allocations)", Ct);

        top.StatusCode.Should().Be(HttpStatusCode.OK, await top.Content.ReadAsStringAsync(Ct));
        using var topJson = await JsonDocument.ParseAsync(await top.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
        topJson.RootElement.GetProperty("@odata.context").GetString().Should().EndWith("#Customers(Orders())/$entity");
        topJson.RootElement.GetProperty("Orders").GetArrayLength().Should().Be(20);
        nested.StatusCode.Should().Be(HttpStatusCode.OK, await nested.Content.ReadAsStringAsync(Ct));
        using var nestedJson = await JsonDocument.ParseAsync(await nested.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
        nestedJson.RootElement.GetProperty("Lines")[0].GetProperty("Allocations").GetArrayLength().Should().Be(20);
    }

    [Fact]
    public async Task Navigation_expanded_twice_with_other_options_keeps_the_last_term()
    {
        await using var host = await SalesHost.StartAsync();

        // ODataLib keeps the options of the last duplicate term; pinned so that a change in ODataLib shows up.
        var top = await host.Client.GetAsync("/odata/Customers(1)?$expand=Orders($top=1),Orders($top=2)", Ct);
        var nested = await host.Client.GetAsync("/odata/Orders(1)?$expand=Lines($top=1),Lines($select=Id)", Ct);

        top.StatusCode.Should().Be(HttpStatusCode.OK, await top.Content.ReadAsStringAsync(Ct));
        using var topJson = await JsonDocument.ParseAsync(await top.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
        topJson.RootElement.GetProperty("Orders").GetArrayLength().Should().Be(2);
        nested.StatusCode.Should().Be(HttpStatusCode.OK, await nested.Content.ReadAsStringAsync(Ct));
        using var nestedJson = await JsonDocument.ParseAsync(await nested.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
        var lines = nestedJson.RootElement.GetProperty("Lines");
        lines.GetArrayLength().Should().Be(3);
        lines[0].EnumerateObject().Select(p => p.Name).Should().Equal("Id");
    }

    [Fact]
    public async Task Too_deep_is_refused()
    {
        var message = await RefusedAsync("Customers?$expand=Orders($expand=Lines($expand=Allocations($expand=Line)))", "Orders/Lines/Allocations/Line");

        message.Should().StartWith("$expand:").And.Contain("3").And.Contain("MaxExpandDepth");
    }

    [Fact]
    public async Task Exactly_the_depth_limit_is_accepted()
    {
        await using var host = await SalesHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Customers(1)?$expand=Orders($expand=Lines($expand=Allocations))", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Too_many_expansions_are_refused()
    {
        var message = await RefusedAsync(
            "Customers?$expand=Orders($expand=Lines),Addresses",
            "MaxExpandCount",
            options: o => o.MaxExpandCount = 2);

        message.Should().StartWith("$expand:").And.Contain("2");
    }

    [Fact]
    public async Task Exactly_the_expansion_count_limit_is_accepted()
    {
        await using var host = await SalesHost.StartAsync(o => o.MaxExpandCount = 3);

        var response = await host.Client.GetAsync("/odata/Customers(1)?$expand=Orders($expand=Lines),Addresses", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Path_plus_depth_over_the_limit_is_refused()
        => await RefusedAsync(
            "Customers(1)/Orders(1)/Lines?$expand=Allocations($expand=Line($expand=Item))",
            "MaxPathNavigations");

    [Fact]
    public async Task Path_plus_depth_at_the_limit_is_accepted()
    {
        await using var host = await SalesHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Customers(1)/Orders(1)/Lines?$expand=Allocations($expand=Line)", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Nested_filter_depth_is_limited()
        => await RefusedAsync($"Orders(1)?$expand=Lines($filter={Uri.EscapeDataString(Nested(33))})", "deeper than 32");

    [Fact]
    public async Task Nested_filter_at_the_depth_limit_is_accepted()
    {
        await using var host = await SalesHost.StartAsync(o => o.MaxFilterNodeCount = 1000);

        var response = await host.Client.GetAsync($"/odata/Orders(1)?$expand=Lines($filter={Uri.EscapeDataString(Nested(32))})", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Long_flat_chain_in_a_nested_filter_is_not_deep()
    {
        await using var host = await SalesHost.StartAsync(o => o.MaxFilterNodeCount = 1000);

        var filter = Uri.EscapeDataString(string.Join(" and ", Enumerable.Repeat("Quantity gt 0", 40)));
        var response = await host.Client.GetAsync($"/odata/Orders(1)?$expand=Lines($filter={filter})", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Namespace_qualified_wildcard_without_expand_is_refused_as_without_expand()
        => await RefusedAsync("Orders(1)?$select=LittleMonkeyGene.OData.Tests.Models.Sales.*", "$select: NamespaceQualifiedWildcardSelectItem is not supported");

    [Fact]
    public async Task Filter_navigations_are_counted_across_the_request()
    {
        var url = "Customers?$filter=" + Uri.EscapeDataString("Orders/any(o: o/Id gt 0)")
            + "&$expand=Orders($filter=" + Uri.EscapeDataString("Customer/Id gt 0") + "),Addresses($filter=" + Uri.EscapeDataString("Customer/Id gt 0") + ")";

        var message = await RefusedAsync(url, "across all its filters", options: o => o.MaxFilterNavigationCount = 2);

        message.Should().StartWith("$filter:").And.Contain("2");
    }

    [Fact]
    public async Task Filter_navigations_within_the_request_budget_are_accepted()
    {
        await using var host = await SalesHost.StartAsync(o => o.MaxFilterNavigationCount = 3);

        var url = "/odata/Customers?$filter=" + Uri.EscapeDataString("Orders/any(o: o/Id gt 0)")
            + "&$expand=Orders($filter=" + Uri.EscapeDataString("Customer/Id gt 0") + "),Addresses($filter=" + Uri.EscapeDataString("Customer/Id gt 0") + ")";
        var response = await host.Client.GetAsync(url, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Expand_on_a_write_response_is_refused()
    {
        await using var host = await SalesHost.StartAsync();

        using var body = new StringContent("""{"CustomerId":1,"City":"Delft"}""", Encoding.UTF8, "application/json");
        var response = await host.Client.PostAsync("/odata/Addresses?$expand=Customer", body, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await MessageOf(response)).Should().Contain("not supported on POST");
    }

    [Fact]
    public async Task Expand_on_count_path_is_refused()
    {
        var message = await RefusedAsync("Orders/$count?$expand=Lines", "$expand");

        message.Should().Be("The query option '$expand' does not apply to $count.");
    }

    [Fact]
    public async Task Refusals_run_no_sql()
    {
        await using var host = await SalesHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Customers(1)?$expand=Gizmos", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        host.Sql.Should().BeEmpty();
    }

    private static string Nested(int levels)
        => levels == 0 ? "Quantity gt 0" : $"Quantity gt 0 and ({Nested(levels - 1)})";

    private static async Task PlainReadIsOkAsync(string url)
    {
        await using var host = await SalesHost.StartAsync();

        var response = await host.Client.GetAsync(url, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
    }

    private static async Task<string> MessageOf(HttpResponseMessage response)
    {
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
        return json.RootElement.GetProperty("error").GetProperty("message").GetString()!;
    }

    private static async Task<string> RefusedAsync(string url, string expected, Action<ODataOptions>? options = null)
    {
        await using var host = await SalesHost.StartAsync(options);

        var response = await host.Client.GetAsync("/odata/" + url, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync(Ct));
        var message = await MessageOf(response);
        message.Should().Contain(expected);
        host.Sql.Should().BeEmpty("a refusal is given before any SQL runs");
        return message;
    }
}
