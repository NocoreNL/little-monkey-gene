using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using LittleMonkeyGene.MultiContext.Tests.Purchasing;
using LittleMonkeyGene.MultiContext.Tests.Shared;
using LittleMonkeyGene.MultiContext.Tests.Store;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene.MultiContext.Tests;

/// <summary>
/// <c>IForContext</c> in the two-context host: a caller context class, a hook and an operation (an operation's authorizer
/// included) limited to one context are invisible to the other, over OData, over GraphQL and in process, while a hook
/// without the marker runs for both. Each test runs on both containers.
/// </summary>
public sealed class IsolationTests
{
    private const string NoBuyerMessage =
        "Required caller context classes were not applied: LittleMonkeyGene.MultiContext.Tests.Shared.BuyerContext (pass Buyer).";

    private const string BuyerRefusedMessage =
        "No caller context class is registered for LittleMonkeyGene.MultiContext.Tests.Shared.Buyer, so the value passed with With would be ignored.";

    private const string SuppliersQuery = "{ suppliers { nodes { id } } }";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Caller context classes
    [Theory]
    [InlineData(TestContainer.Microsoft)]
    [InlineData(TestContainer.Autofac)]
    public async Task A_required_caller_context_for_purchasing_does_not_block_the_store(TestContainer container)
    {
        await using var host = await TwoContextHost.StartAsync(container);
        using var client = host.Client(buyer: null);
        using var endpoint = host.GraphQL("/store/graphql", buyer: null);

        var odata = await client.GetAsync("/store/odata/Suppliers", Ct);
        var graphQL = await endpoint.QueryAsync(SuppliersQuery);
        await using var scope = host.Services.CreateAsyncScope();
        var inProcess = await scope.ServiceProvider.GetRequiredService<IApi<StoreContext>>()
            .For(TwoContextHost.Alice).For(new Tenant(1)).Query<Supplier>().ToListAsync(Ct);

        odata.StatusCode.Should().Be(HttpStatusCode.OK, await odata.Content.ReadAsStringAsync(Ct));
        graphQL.ErrorList.Should().BeEmpty();
        inProcess.IsSuccess.Should().BeTrue();
    }

    [Theory]
    [InlineData(TestContainer.Microsoft)]
    [InlineData(TestContainer.Autofac)]
    public async Task Purchasing_still_requires_its_buyer(TestContainer container)
    {
        await using var host = await TwoContextHost.StartAsync(container);

        using (var client = host.Client(buyer: null))
        using (var endpoint = host.GraphQL("/purchasing/graphql", buyer: null))
        {
            (await client.GetAsync("/purchasing/odata/Suppliers", Ct)).StatusCode.Should().Be(HttpStatusCode.InternalServerError);
            var graphQL = await endpoint.QueryAsync(SuppliersQuery);
            graphQL.ErrorCodes.Should().Equal("INTERNAL");
            await using var scope = host.Services.CreateAsyncScope();
            var api = scope.ServiceProvider.GetRequiredService<IApi<PurchasingContext>>();

            // LMG017 rightly reports this chain at compile time; the test exists to see the run-time check as well.
#pragma warning disable LMG017
            await api.Invoking(a => a.For(TwoContextHost.Alice).For(new Tenant(1)).Query<Supplier>().ToListAsync(Ct))
                .Should().ThrowAsync<InvalidOperationException>().WithMessage(NoBuyerMessage);
#pragma warning restore LMG017
        }

        using (var client = host.Client(buyer: "b"))
        using (var endpoint = host.GraphQL("/purchasing/graphql", buyer: "b"))
        {
            var odata = await client.GetAsync("/purchasing/odata/Suppliers", Ct);
            odata.StatusCode.Should().Be(HttpStatusCode.OK, await odata.Content.ReadAsStringAsync(Ct));
            (await endpoint.QueryAsync(SuppliersQuery)).ErrorList.Should().BeEmpty();
            await using var scope = host.Services.CreateAsyncScope();
            var inProcess = await scope.ServiceProvider.GetRequiredService<IApi<PurchasingContext>>()
                .For(TwoContextHost.Alice).For(new Tenant(1)).For(new Buyer("b")).Query<Supplier>().ToListAsync(Ct);
            inProcess.IsSuccess.Should().BeTrue();
        }
    }

    [Theory]
    [InlineData(TestContainer.Microsoft)]
    [InlineData(TestContainer.Autofac)]
    public async Task A_value_for_a_class_limited_to_the_other_context_is_refused(TestContainer container)
    {
        await using (var host = await TwoContextHost.StartAsync(container))
        {
            await using var scope = host.Services.CreateAsyncScope();
            var api = scope.ServiceProvider.GetRequiredService<IApi<StoreContext>>();
            await api.Invoking(a => a.For(TwoContextHost.Alice).For(new Tenant(1)).With(new Buyer("b")).Query<Supplier>().ToListAsync(Ct))
                .Should().ThrowAsync<InvalidOperationException>().WithMessage(BuyerRefusedMessage);

            using var client = host.Client();
            var defaults = await client.GetAsync("/store/odata/Suppliers", Ct);
            defaults.StatusCode.Should().Be(HttpStatusCode.OK, "each default callback adds only its own context's values");
        }

        // The shape a callback shared by both contexts takes: it adds the buyer to the store's values too.
        await using (var shared = await TwoContextHost.StartAsync(
            container,
            storeValues: static (_, v) =>
            {
                v.Add(new Tenant(1));
                v.With(new Buyer("b"));
            }))
        {
            using var client = shared.Client();
            (await client.GetAsync("/store/odata/Suppliers", Ct)).StatusCode.Should().Be(HttpStatusCode.InternalServerError);
            shared.Logs.Entries.Should().Contain(e => e.Level == LogLevel.Error
                && e.Exception is InvalidOperationException
                && e.Exception.Message == BuyerRefusedMessage);
        }

        AddOverloads(typeof(PurchasingContextApi), typeof(PurchasingContext)).Should().ContainSingle();
        AddOverloads(typeof(StoreContextApi), typeof(StoreContext)).Should().BeEmpty();
    }

    // Hooks
    [Theory]
    [InlineData(TestContainer.Microsoft)]
    [InlineData(TestContainer.Autofac)]
    public async Task A_hook_limited_to_purchasing_does_not_run_for_store_writes_of_the_shared_type(TestContainer container)
    {
        await using var host = await TwoContextHost.StartAsync(container);
        var trail = host.Services.GetRequiredService<AuditTrail>();
        var expected = $"purchasing:{TwoContextHost.AcmeId}";

        var store = await PatchAsync(host, $"/store/odata/Suppliers({TwoContextHost.AcmeId})", """{ "Name": "ACME Store" }""");
        store.IsSuccessStatusCode.Should().BeTrue(await store.Content.ReadAsStringAsync(Ct));
        trail.Entries.Should().BeEmpty();

        var purchasing = await PatchAsync(host, $"/purchasing/odata/Suppliers({TwoContextHost.AcmeId})", """{ "Name": "ACME Purchasing" }""");
        purchasing.IsSuccessStatusCode.Should().BeTrue(await purchasing.Content.ReadAsStringAsync(Ct));
        trail.Entries.Should().Equal(expected);

        (await UpdateNameInProcessAsync(host, "store", "ACME In Store")).IsSuccess.Should().BeTrue();
        trail.Entries.Should().Equal(expected);

        (await UpdateNameInProcessAsync(host, "purchasing", "ACME In Purchasing")).IsSuccess.Should().BeTrue();
        trail.Entries.Should().Equal(expected, expected);
    }

    [Theory]
    [InlineData(TestContainer.Microsoft)]
    [InlineData(TestContainer.Autofac)]
    public async Task A_hook_without_the_marker_runs_for_both(TestContainer container)
    {
        await using var host = await TwoContextHost.StartAsync(container);

        foreach (var prefix in new[] { "store", "purchasing" })
        {
            var odata = await PatchAsync(host, $"/{prefix}/odata/Suppliers({TwoContextHost.AcmeId})", """{ "Code": " " }""");
            odata.StatusCode.Should().Be(HttpStatusCode.BadRequest, prefix);
            (await ErrorMessageOfAsync(odata)).Should().Be("A supplier needs a code.", prefix);

            using var endpoint = host.GraphQL($"/{prefix}/graphql");
            var graphQL = await endpoint.QueryAsync($$"""mutation { updateSupplier(input: { id: {{TwoContextHost.AcmeId}}, code: " " }) { id } }""");
            graphQL.ErrorCodes.Should().Equal("INVALID");
            graphQL.ErrorList[0].GetProperty("message").GetString().Should().Be("A supplier needs a code.", prefix);

            var inProcess = await UpdateCodeInProcessAsync(host, prefix, " ");
            inProcess.IsSuccess.Should().BeFalse(prefix);
            inProcess.Problem!.Kind.Should().Be(ProblemKind.Invalid);
            inProcess.Problem.Message.Should().Be("A supplier needs a code.", prefix);
        }
    }

    // Operations and their authorizers
    [Theory]
    [InlineData(TestContainer.Microsoft)]
    [InlineData(TestContainer.Autofac)]
    public async Task An_operation_limited_to_the_store_is_not_served_by_purchasing(TestContainer container)
    {
        await using var host = await TwoContextHost.StartAsync(container);
        using var client = host.Client();

        var store = await client.GetAsync("/store/odata/StoreTotal()", Ct);
        var storeBody = await store.Content.ReadAsStringAsync(Ct);
        store.StatusCode.Should().Be(HttpStatusCode.OK, storeBody);
        using (var json = JsonDocument.Parse(storeBody))
        {
            json.RootElement.GetProperty("value").GetInt32().Should().Be(2, "tenant 1 has two products");
        }

        (await client.GetAsync("/purchasing/odata/StoreTotal()", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await QueryFieldsAsync(host, "/store/graphql")).Should().Contain("storeTotal");
        (await QueryFieldsAsync(host, "/purchasing/graphql")).Should().NotContain("storeTotal");

        typeof(StoreContextApi).GetMethod("StoreTotalAsync", BindingFlags.Public | BindingFlags.Static).Should().NotBeNull();
        typeof(PurchasingContextApi).GetMethod("StoreTotalAsync", BindingFlags.Public | BindingFlags.Static).Should().BeNull();
    }

    [Theory]
    [InlineData(TestContainer.Microsoft)]
    [InlineData(TestContainer.Autofac)]
    public async Task An_operation_authorizer_limited_to_the_store_leaves_purchasing_unauthorized(TestContainer container)
    {
        await using var host = await TwoContextHost.StartAsync(container);
        using var client = host.Client();

        // The models are built, and their startup warnings logged, by the first request to each context.
        (await client.GetAsync("/store/odata/Suppliers", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync("/purchasing/odata/Suppliers", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        var unauthorized = host.Logs.Entries.Where(e => e.EventId.Id == 3).Select(e => e.Message).ToList();
        unauthorized.Where(m => m.StartsWith("Operation SupplierAverage ", StringComparison.Ordinal)).Should().Equal(
            "Operation SupplierAverage of PurchasingContext has no IAuthorize<SupplierAverage>; it is allowed to every caller the bound type allows.");
        unauthorized.Where(m => m.StartsWith("Operation SupplierCount ", StringComparison.Ordinal)).Should().BeEquivalentTo(
            "Operation SupplierCount of StoreContext has no IAuthorize<SupplierCount>; it is allowed to every caller the bound type allows.",
            "Operation SupplierCount of PurchasingContext has no IAuthorize<SupplierCount>; it is allowed to every caller the bound type allows.");
    }

    private static IEnumerable<MethodInfo> AddOverloads(Type api, Type context)
        => api.GetMethods(BindingFlags.Public | BindingFlags.Static).Where(m =>
            m.Name == "Add"
            && m.GetParameters() is [var values, var value]
            && values.ParameterType == typeof(CallerValues<>).MakeGenericType(context)
            && value.ParameterType == typeof(Buyer));

    private static async Task<HttpResponseMessage> PatchAsync(TwoContextHost host, string url, string json)
    {
        using var client = host.Client();
        using var request = new HttpRequestMessage(HttpMethod.Patch, url) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        return await client.SendAsync(request, Ct);
    }

    private static async Task<string?> ErrorMessageOfAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return json.RootElement.GetProperty("error").GetProperty("message").GetString();
    }

    private static Task<ApiResult<Versioned<Supplier>>> UpdateNameInProcessAsync(TwoContextHost host, string prefix, string name)
        => UpdateInProcessAsync(host, prefix, c => c.Set(s => s.Name, name));

    private static Task<ApiResult<Versioned<Supplier>>> UpdateCodeInProcessAsync(TwoContextHost host, string prefix, string code)
        => UpdateInProcessAsync(host, prefix, c => c.Set(s => s.Code, code));

    private static async Task<ApiResult<Versioned<Supplier>>> UpdateInProcessAsync(TwoContextHost host, string prefix, Action<Changes<Supplier>> changes)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return prefix == "store"
            ? await scope.ServiceProvider.GetRequiredService<IApi<StoreContext>>()
                .For(TwoContextHost.Alice).For(new Tenant(1)).UpdateAsync(TwoContextHost.AcmeId, changes, cancellationToken: Ct)
            : await scope.ServiceProvider.GetRequiredService<IApi<PurchasingContext>>()
                .For(TwoContextHost.Alice).For(new Tenant(1)).For(new Buyer("b")).UpdateAsync(TwoContextHost.AcmeId, changes, cancellationToken: Ct);
    }

    private static async Task<IReadOnlyList<string?>> QueryFieldsAsync(TwoContextHost host, string path)
    {
        using var endpoint = host.GraphQL(path);
        var response = await endpoint.QueryAsync("""{ __type(name: "Query") { fields { name } } }""");
        response.ErrorList.Should().BeEmpty();
        return [.. response.Data.GetProperty("__type").GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("name").GetString())];
    }
}
