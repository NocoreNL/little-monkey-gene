using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using LittleMonkeyGene.Samples.Tiered.Api;
using LittleMonkeyGene.Samples.Tiered.Data;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Tiered.Tests;

/// <summary>
/// The tiered sample: a data model in a project that does not reference LittleMonkeyGene, declared by
/// <see cref="InventoryApi"/> with <c>[ApiContext&lt;InventoryContext&gt;]</c> in the API project, and served through
/// OData, GraphQL and the in-process API from the classes the generator wrote there.
/// </summary>
public sealed class TieredTests
{
    private const string NegativeQuantity = "The quantity of an item cannot be negative.";

    private static readonly int[] ItemIds = [1, 2, 3];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The projects and the generated names
    [Fact]
    public void The_data_model_references_nothing_of_LittleMonkeyGene()
        => typeof(InventoryContext).Assembly.GetReferencedAssemblies()
            .Select(a => a.Name)
            .Should().NotContain(n => n!.StartsWith("LittleMonkeyGene", StringComparison.Ordinal));

    [Fact]
    public void The_generated_classes_have_the_names_of_the_context_in_the_api_namespace()
    {
        typeof(InventoryContextApi).Namespace.Should().Be("LittleMonkeyGene.Samples.Tiered.Api");
        typeof(InventoryContextOData).Namespace.Should().Be("LittleMonkeyGene.Samples.Tiered.Api");
        typeof(InventoryContextGraphQL).Namespace.Should().Be("LittleMonkeyGene.Samples.Tiered.Api");

        PublicStaticMethodNames(typeof(InventoryContextApi))
            .Should().Contain(["AddInventoryContextApi", "ValidateInventoryContextApi", "BuildModel"]);
        PublicStaticMethodNames(typeof(InventoryContextOData)).Should().Contain("AddInventoryContextOData");
        PublicStaticMethodNames(typeof(InventoryContextGraphQL)).Should().Contain("AddInventoryContextGraphQL");
    }

    // Reads through the three surfaces
    [Fact]
    public async Task OData_reads_items()
    {
        await using var host = await TieredHost.StartAsync();

        using var json = JsonDocument.Parse(await host.Client.GetStringAsync("/odata/Items?$orderby=Id", Ct));

        json.RootElement.GetProperty("value").EnumerateArray().Select(i => i.GetProperty("Id").GetInt32())
            .Should().Equal(ItemIds);
    }

    [Fact]
    public async Task GraphQL_reads_items()
    {
        await using var host = await TieredHost.StartAsync();

        var response = await host.Client.QueryAsync("{ items(order: { id: ASC }) { nodes { id } } }", cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        response.Data.GetProperty("items").GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("id").GetInt32())
            .Should().Equal(ItemIds);
    }

    [Fact]
    public async Task InProcess_reads_items()
    {
        await using var host = await TieredHost.StartAsync();
        await using var scope = host.Services.CreateAsyncScope();
        var api = scope.ServiceProvider.GetRequiredService<IApi<InventoryContext>>();

        var result = await api.For(TieredHost.Alice).Query<Item>().OrderBy(i => i.Id).ToListAsync(Ct);

        result.IsSuccess.Should().BeTrue();
        result.Value.Select(i => i.Id).Should().Equal(ItemIds);
    }

    // What InventoryApi configures, and the hook beside it
    [Fact]
    public async Task The_hidden_set_is_hidden_everywhere()
    {
        await using var host = await TieredHost.StartAsync();

        var metadata = await host.Client.GetStringAsync("/odata/$metadata", Ct);
        var query = await host.Client.QueryAsync("""{ __type(name: "Query") { fields { name } } }""", cancellationToken: Ct);
        await using var scope = host.Services.CreateAsyncScope();
        var read = await scope.ServiceProvider.GetRequiredService<IApi<InventoryContext>>()
            .For(TieredHost.Alice).Query<AuditRecord>().ToListAsync(Ct);

        metadata.Should().NotContain("AuditRecord");
        query.ErrorList.Should().BeEmpty();
        var fields = query.Data.GetProperty("__type").GetProperty("fields").EnumerateArray()
            .Select(f => f.GetProperty("name").GetString()).ToList();
        fields.Should().Contain("items");
        fields.Should().NotContain(f => f!.StartsWith("auditRecord", StringComparison.Ordinal));
        read.Problem!.Kind.Should().Be(ProblemKind.NotFound);
        read.Problem.Message.Should().Be("There is no entity set of AuditRecord.");
    }

    [Fact]
    public async Task The_hook_of_the_api_project_runs()
    {
        await using var host = await TieredHost.StartAsync();

        using var content = new StringContent("""{"Name":"Spring","Quantity":-1,"WarehouseId":1}""", Encoding.UTF8, "application/json");
        using var response = await host.Client.PostAsync("/odata/Items", content, Ct);
        using var error = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        await using var scope = host.Services.CreateAsyncScope();
        var inserted = await scope.ServiceProvider.GetRequiredService<IApi<InventoryContext>>()
            .For(TieredHost.Alice).InsertAsync(new Item { Name = "Spring", Quantity = -1, WarehouseId = 1 }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        error.RootElement.GetProperty("error").GetProperty("message").GetString().Should().Be(NegativeQuantity);
        inserted.Problem!.Kind.Should().Be(ProblemKind.Invalid);
        inserted.Problem.Message.Should().Be(NegativeQuantity);
    }

    [Fact]
    public async Task The_EDM_namespace_is_the_data_model_namespace_unless_set()
    {
        await using var host = await TieredHost.StartAsync();

        var metadata = await host.Client.GetStringAsync("/odata/$metadata", Ct);

        metadata.Should().Contain("Namespace=\"LittleMonkeyGene.Samples.Tiered.Data\"");
        metadata.Should().NotContain("Namespace=\"LittleMonkeyGene.Samples.Tiered.Api\"");
    }

    private static IEnumerable<string> PublicStaticMethodNames(Type type)
        => type.GetMethods(BindingFlags.Public | BindingFlags.Static).Select(m => m.Name);
}
