using System.Text.Json.Nodes;
using LittleMonkeyGene.OData.Tests.Models;
using LittleMonkeyGene.OData.Tests.Models.Sales;
using LittleMonkeyGene.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene.OData.Tests.Http;

/// <summary>
/// <see cref="ODataOptions.Namespace"/>: the EDM namespace of one endpoint, the context's CLR namespace by default,
/// checked when the endpoint is mapped.
/// </summary>
public sealed class NamespaceOptionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // What the endpoint publishes
    [Fact]
    public async Task The_default_namespace_is_the_context_namespace()
    {
        await using var host = await SalesHost.StartAsync();

        var metadata = await host.Client.GetStringAsync("/odata/$metadata", Ct);

        metadata.Should().Contain($"<Schema Namespace=\"{typeof(SalesContext).Namespace}\"");
    }

    [Fact]
    public async Task An_endpoint_takes_its_own_namespace()
    {
        await using var host = await SalesHost.StartAsync(options: o => o.Namespace = "Contoso.Sales");

        var metadata = await host.Client.GetStringAsync("/odata/$metadata", Ct);

        metadata.Should().Contain("<Schema Namespace=\"Contoso.Sales\"");
        metadata.Should().Contain("<EntitySet Name=\"Customers\" EntityType=\"Contoso.Sales.Customer\"");
        metadata.Should().NotContain(typeof(SalesContext).Namespace!);
    }

    [Fact]
    public async Task Two_endpoints_of_one_context_publish_their_own_namespaces()
    {
        await using var host = await SalesHost.StartAsync(
            options: o => o.Namespace = "Contoso.Sales",
            secondEndpoint: o => o.Namespace = "Contoso.Orders");

        var first = await host.Client.GetStringAsync("/odata/$metadata", Ct);
        var second = await host.Client.GetStringAsync("/odata2/$metadata", Ct);
        var firstSchemas = await SchemaNamesAsync(host, "/odata/$openapi");
        var secondSchemas = await SchemaNamesAsync(host, "/odata2/$openapi");

        first.Should().Contain("<Schema Namespace=\"Contoso.Sales\"").And.NotContain("Contoso.Orders");
        second.Should().Contain("<Schema Namespace=\"Contoso.Orders\"").And.NotContain("Contoso.Sales");
        firstSchemas.Should().Contain("Contoso.Sales.Customer").And.NotContain(n => n.StartsWith("Contoso.Orders.", StringComparison.Ordinal));
        secondSchemas.Should().Contain("Contoso.Orders.Customer").And.NotContain(n => n.StartsWith("Contoso.Sales.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_model_is_validated_and_logged_once_for_two_namespaces()
    {
        // The Shop host's API model registers no navigation, so its model has warnings.
        await using var host = await ODataTestHost.StartAsync(
            configure: o => o.Namespace = "Contoso.Shop",
            endpoints: app => app.MapOData<ShopContext>("odata2", configure: o => o.Namespace = "Contoso.Store"));

        var first = await host.Client.GetStringAsync("/odata/$metadata", Ct);
        var second = await host.Client.GetStringAsync("/odata2/$metadata", Ct);

        first.Should().Contain("<Schema Namespace=\"Contoso.Shop\"");
        second.Should().Contain("<Schema Namespace=\"Contoso.Store\"");
        var warnings = host.Logs.Entries.Where(e => e.Level == LogLevel.Warning).Select(e => e.Message).ToList();
        warnings.Should().Contain(
            [
                "OData model of ShopContext: Navigation 'Products' of entity type Category is not registered in the API model; it is left out.",
                "OData model of ShopContext: Navigation 'Category' of entity type Product is not registered in the API model; it is left out.",
            ]);
        warnings.Should().OnlyHaveUniqueItems();
    }

    // What MapOData refuses
    [Theory]
    [InlineData("")]
    [InlineData("1Shop")]
    [InlineData("Shop..Sales")]
    [InlineData(".Shop")]
    [InlineData("Shop.")]
    [InlineData("Shop Sales")]
    [InlineData("Shop-Sales")]
    [InlineData("Shop.Abcdefghijklmnopqrstuvwxyzabcdefghijklmnopqrstuvwxyzabcdefghijklmnopqrstuvwxyzabcdefghijklmnopqrstuvwxyzabcdefghijklmnopqrstuvwxyz")]
    public void Invalid_namespaces_are_refused_by_MapOData(string value)
    {
        var act = () => Map(value);

        RefusedAsInvalid(act, value);
    }

    [Theory]
    [InlineData("Edm")]
    [InlineData("edm")]
    [InlineData("odata")]
    [InlineData("System")]
    [InlineData("Transient")]
    [InlineData("Org.OData")]
    [InlineData("org.odata.Core.V1")]
    public void Reserved_namespaces_are_refused_by_MapOData(string value)
    {
        var act = () => Map(value);

        Refused(act, $"The namespace '{value}' is reserved by OData.");
    }

    [Fact]
    public void A_segment_of_128_characters_is_taken()
    {
        var act = () => Map("Shop." + new string('a', 128));

        act.Should().NotThrow();
    }

    [Fact]
    public void A_segment_of_129_characters_is_refused()
    {
        var value = "Shop." + new string('a', 129);

        var act = () => Map(value);

        RefusedAsInvalid(act, value);
    }

    [Fact]
    public void A_namespace_longer_than_511_characters_is_refused()
    {
        var value = string.Join('.', Enumerable.Repeat(new string('a', 100), 5)) + ".abcdefg";

        var act = () => Map(value);

        value.Length.Should().Be(512);
        RefusedAsInvalid(act, value);
    }

    [Theory]
    [InlineData("Shop")]
    [InlineData("Contoso.Shop")]
    [InlineData("_Internal.V2")]
    [InlineData("Ünïcode.Shop")]
    [InlineData("Organisation.OData")]
    [InlineData("Org.ODataTools")]
    public void Valid_namespaces_are_taken(string value)
    {
        var act = () => Map(value);

        act.Should().NotThrow();
    }

    private static void RefusedAsInvalid(Action act, string value)
        => Refused(act, $"The namespace '{value}' is not valid: an EDM namespace is one or more identifiers separated by dots, such as 'Contoso.Shop'.");

    private static void Refused(Action act, string message)
        => act.Should().Throw<ArgumentException>()
            .WithParameterName(nameof(ODataOptions.Namespace))
            .Which.Message.Should().Be($"{message} (Parameter 'Namespace')");

    private static void Map(string edmNamespace)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Services.AddTestModel<ShopContext>(b => b);
        builder.Services.AddOData<ShopContext>(() => ShopOData.Entries);
        using var app = builder.Build();

        app.MapOData<ShopContext>("odata", configure: o => o.Namespace = edmNamespace);
    }

    private static async Task<IReadOnlyList<string>> SchemaNamesAsync(SalesHost host, string path)
    {
        var document = JsonNode.Parse(await host.Client.GetStringAsync(path, Ct))!;
        return [.. document["components"]!["schemas"]!.AsObject().Select(p => p.Key)];
    }
}
