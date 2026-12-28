using System.Net;
using System.Text;
using System.Text.Json;
using HotChocolate;
using HotChocolate.Types;
using LittleMonkeyGene.MultiContext.Tests.Purchasing;
using LittleMonkeyGene.MultiContext.Tests.Shared;
using LittleMonkeyGene.MultiContext.Tests.Store;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene.MultiContext.Tests;

/// <summary>
/// One question asked of the two-context host through OData, GraphQL and the in-process API: all three answer the same
/// ids in the same order, and each context answers from its own model and its own database. Nothing here uses
/// <c>IForContext</c>: the per-context models and endpoints alone keep the two apart.
/// </summary>
public sealed class ParityTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Store_products_ordered_by_name()
    {
        await using var host = await TwoContextHost.StartAsync();

        await AssertProductsByNameAsync(host);
    }

    [Fact]
    public async Task Purchase_orders_by_quantity()
    {
        await using var host = await TwoContextHost.StartAsync();

        await AssertOrdersByQuantityAsync(host);
    }

    [Fact]
    public async Task Suppliers_of_tenant_1_through_either_context()
    {
        await using var host = await TwoContextHost.StartAsync();
        int[] both = [TwoContextHost.AcmeId, TwoContextHost.BoltId];

        (await SupplierIdsAsync(host, "store")).Should().Equal(both);
        (await SupplierIdsAsync(host, "purchasing")).Should().Equal(both);

        using var client = host.Client();
        using var body = new StringContent("""{ "Code": "DRILL", "Name": "Drill Ltd", "TenantId": 1 }""", Encoding.UTF8, "application/json");
        var insert = await client.PostAsync("/store/odata/Suppliers", body, Ct);
        insert.StatusCode.Should().Be(HttpStatusCode.Created, await insert.Content.ReadAsStringAsync(Ct));
        using var created = JsonDocument.Parse(await insert.Content.ReadAsStringAsync(Ct));
        var drill = created.RootElement.GetProperty("Id").GetInt32();

        (await SupplierIdsAsync(host, "store")).Should().Equal([.. both, drill], "the store's database has the new supplier");
        (await SupplierIdsAsync(host, "purchasing")).Should().Equal(both, "purchasing has a database of its own");
    }

    [Fact]
    public async Task Each_endpoint_serves_its_own_sets()
    {
        await using var host = await TwoContextHost.StartAsync();
        using var client = host.Client();

        var store = await MetadataAsync(client, "/store/odata/$metadata");
        store.Should().Contain("<Schema Namespace=\"LittleMonkeyGene.MultiContext.Tests.Store\"")
            .And.Contain("<EntitySet Name=\"Products\"")
            .And.NotContain("PurchaseOrders");
        var purchasing = await MetadataAsync(client, "/purchasing/odata/$metadata");
        purchasing.Should().Contain("<Schema Namespace=\"Contoso.Purchasing\"")
            .And.Contain("<EntitySet Name=\"PurchaseOrders\"")
            .And.NotContain("Products");

        (await QueryFieldsAsync(host, "/store/graphql")).Should().Contain("products").And.NotContain("purchaseOrders");
        (await QueryFieldsAsync(host, "/purchasing/graphql")).Should().Contain("purchaseOrders").And.NotContain("products");
    }

    [Fact]
    public async Task Each_IApi_has_its_own_model()
    {
        await using var host = await TwoContextHost.StartAsync();
        await using var scope = host.Services.CreateAsyncScope();

        var orders = await scope.ServiceProvider.GetRequiredService<IApi<StoreContext>>()
            .For(TwoContextHost.Alice).For(new Tenant(1)).Query<PurchaseOrder>().ToListAsync(Ct);
        orders.IsSuccess.Should().BeFalse();
        orders.Problem!.Kind.Should().Be(ProblemKind.NotFound);
        orders.Problem.Message.Should().Be("There is no entity set of PurchaseOrder.");

        var products = await scope.ServiceProvider.GetRequiredService<IApi<PurchasingContext>>()
            .For(TwoContextHost.Alice).For(new Tenant(1)).For(new Buyer(TwoContextHost.DefaultBuyer)).Query<Product>().ToListAsync(Ct);
        products.IsSuccess.Should().BeFalse();
        products.Problem!.Kind.Should().Be(ProblemKind.NotFound);
        products.Problem.Message.Should().Be("There is no entity set of Product.");
    }

    [Fact]
    public async Task Both_contexts_start_and_validate()
    {
        await using var host = await TwoContextHost.StartAsync();

        host.Services.Invoking(s => s.ValidateStoreContextApi()).Should().NotThrow();
        host.Services.Invoking(s => s.ValidatePurchasingContextApi()).Should().NotThrow();
    }

    [Fact]
    public async Task Both_contexts_run_on_Autofac()
    {
        await using var host = await TwoContextHost.StartAsync(TestContainer.Autofac);

        await AssertProductsByNameAsync(host);
        await AssertOrdersByQuantityAsync(host);
    }

    // Per-request state, and the startup messages of two contexts
    [Fact]
    public async Task A_GraphQL_request_to_one_context_may_call_the_other_in_process()
    {
        await using var host = await TwoContextHost.StartAsync(
            services: static s => s.AddStoreContextGraphQL().AddTypeExtension<PurchasingFields>());
        using var endpoint = host.GraphQL("/store/graphql");

        var response = await endpoint.QueryAsync("{ products { nodes { id } } purchaseOrderCount }");

        response.ErrorList.Should().BeEmpty();
        response.Data.GetProperty("products").GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("id").GetInt32())
            .Should().BeEquivalentTo([TwoContextHost.SawId, TwoContextHost.HammerId]);
        response.Data.GetProperty("purchaseOrderCount").GetInt32().Should().Be(2);
    }

    [Fact]
    public async Task Startup_warnings_of_two_contexts_name_their_context()
    {
        await using var host = await TwoContextHost.StartAsync(minimumLevel: LogLevel.Information);
        using var client = host.Client();

        (await client.GetAsync("/store/odata/Products", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync("/purchasing/odata/PurchaseOrders", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        host.Logs.Entries.Where(e => e.EventId.Id == 3 && e.Message.StartsWith("Operation SupplierCount ", StringComparison.Ordinal))
            .Select(e => e.Message).Should().BeEquivalentTo(
            "Operation SupplierCount of StoreContext has no IAuthorize<SupplierCount>; it is allowed to every caller the bound type allows.",
            "Operation SupplierCount of PurchasingContext has no IAuthorize<SupplierCount>; it is allowed to every caller the bound type allows.");
        var limiting = host.Logs.Entries.Where(e => e.EventId.Id == 105).Select(e => e.Message).ToList();
        limiting.Should().HaveCount(2);
        limiting.Should().ContainSingle(m => m.StartsWith("OData of StoreContext: expanded collections limited in the database: ", StringComparison.Ordinal));
        limiting.Should().ContainSingle(m => m.StartsWith("OData of PurchasingContext: expanded collections limited in the database: ", StringComparison.Ordinal));
    }

    private static async Task AssertProductsByNameAsync(TwoContextHost host)
    {
        int[] expected = [TwoContextHost.HammerId, TwoContextHost.SawId];

        (await ODataIdsAsync(host, "/store/odata/Products?$orderby=Name")).Should().Equal(expected);
        (await GraphQLIdsAsync(host, "/store/graphql", "products(order: { name: ASC })", "products")).Should().Equal(expected);
        await using var scope = host.Services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<IApi<StoreContext>>()
            .For(TwoContextHost.Alice).For(new Tenant(1)).Query<Product>().OrderBy(p => p.Name).ToListAsync(Ct);
        result.IsSuccess.Should().BeTrue();
        result.Value.Select(p => p.Id).Should().Equal(expected);
    }

    private static async Task AssertOrdersByQuantityAsync(TwoContextHost host)
    {
        int[] expected = [TwoContextHost.SmallOrderId, TwoContextHost.LargeOrderId];

        (await ODataIdsAsync(host, "/purchasing/odata/PurchaseOrders?$orderby=Quantity")).Should().Equal(expected);
        (await GraphQLIdsAsync(host, "/purchasing/graphql", "purchaseOrders(order: { quantity: ASC })", "purchaseOrders")).Should().Equal(expected);
        await using var scope = host.Services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<IApi<PurchasingContext>>()
            .For(TwoContextHost.Alice).For(new Tenant(1)).For(new Buyer(TwoContextHost.DefaultBuyer)).Query<PurchaseOrder>().OrderBy(o => o.Quantity).ToListAsync(Ct);
        result.IsSuccess.Should().BeTrue();
        result.Value.Select(o => o.Id).Should().Equal(expected);
    }

    /// <summary>
    /// Asks one context for tenant 1's suppliers by id, through all three: they must agree, and the answer is returned.
    /// </summary>
    private static async Task<IReadOnlyList<int>> SupplierIdsAsync(TwoContextHost host, string prefix)
    {
        var odata = await ODataIdsAsync(host, $"/{prefix}/odata/Suppliers?$orderby=Id");
        var graphQL = await GraphQLIdsAsync(host, $"/{prefix}/graphql", "suppliers(order: { id: ASC })", "suppliers");
        await using var scope = host.Services.CreateAsyncScope();
        var inProcess = prefix == "store"
            ? await scope.ServiceProvider.GetRequiredService<IApi<StoreContext>>()
                .For(TwoContextHost.Alice).For(new Tenant(1)).Query<Supplier>().OrderBy(s => s.Id).ToListAsync(Ct)
            : await scope.ServiceProvider.GetRequiredService<IApi<PurchasingContext>>()
                .For(TwoContextHost.Alice).For(new Tenant(1)).For(new Buyer(TwoContextHost.DefaultBuyer)).Query<Supplier>().OrderBy(s => s.Id).ToListAsync(Ct);
        inProcess.IsSuccess.Should().BeTrue();

        graphQL.Should().Equal(odata);
        inProcess.Value.Select(s => s.Id).Should().Equal(odata);
        return odata;
    }

    private static async Task<IReadOnlyList<int>> ODataIdsAsync(TwoContextHost host, string url)
    {
        using var client = host.Client();
        var response = await client.GetAsync(url, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        using var json = JsonDocument.Parse(body);
        return [.. json.RootElement.GetProperty("value").EnumerateArray().Select(e => e.GetProperty("Id").GetInt32())];
    }

    private static async Task<IReadOnlyList<int>> GraphQLIdsAsync(TwoContextHost host, string path, string field, string name)
    {
        using var endpoint = host.GraphQL(path);
        var response = await endpoint.QueryAsync($"{{ {field} {{ nodes {{ id }} }} }}");
        response.ErrorList.Should().BeEmpty();
        return [.. response.Data.GetProperty(name).GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("id").GetInt32())];
    }

    private static async Task<string> MetadataAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return body;
    }

    private static async Task<IReadOnlyList<string?>> QueryFieldsAsync(TwoContextHost host, string path)
    {
        using var endpoint = host.GraphQL(path);
        var response = await endpoint.QueryAsync("""{ __type(name: "Query") { fields { name } } }""");
        response.ErrorList.Should().BeEmpty();
        return [.. response.Data.GetProperty("__type").GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("name").GetString())];
    }

    /// <summary>
    /// A host field of the store's schema that asks the purchasing context, in process, from within a store request.
    /// </summary>
    [ExtendObjectType("Query")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Hot Chocolate makes fields of instance methods only.")]
    public sealed class PurchasingFields
    {
        /// <summary>
        /// Counts tenant 1's purchase orders through <see cref="IApi{TContext}"/> of <see cref="PurchasingContext"/>.
        /// </summary>
        /// <param name="api">The purchasing API, from the request's scope.</param>
        /// <param name="cancellationToken">Cancels the read.</param>
        /// <returns>The number of orders.</returns>
        public async Task<int> PurchaseOrderCount([Service] IApi<PurchasingContext> api, CancellationToken cancellationToken)
        {
            var orders = await api.For(TwoContextHost.Alice).For(new Tenant(1)).For(new Buyer(TwoContextHost.DefaultBuyer)).Query<PurchaseOrder>().ToListAsync(cancellationToken);
            return orders.IsSuccess ? orders.Value.Count : throw new InvalidOperationException(orders.Problem!.Message);
        }
    }
}
