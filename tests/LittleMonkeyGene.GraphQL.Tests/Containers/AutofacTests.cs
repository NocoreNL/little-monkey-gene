using System.Net;
using System.Text;
using System.Text.Json;
using Autofac.Extensions.DependencyInjection;
using LittleMonkeyGene.GraphQL.Tests.Http;
using LittleMonkeyGene.Samples.Shop;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.GraphQL.Tests.Containers;

/// <summary>
/// The sample's own <c>Program</c> under Autofac, with nothing registered for Autofac beyond
/// <c>AutofacServiceProviderFactory</c>: both endpoints answer as they do under the Microsoft container.
/// </summary>
public sealed class AutofacTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Hosts_are_built_on_Autofac(bool contextFactory)
    {
        await using var shop = await ShopFactory.StartAsync(container: TestContainer.Autofac, contextFactory: contextFactory);
        await using var host = await GraphQLTestHost.StartAsync(container: TestContainer.Autofac, factory: contextFactory);

        shop.Services.Should().BeOfType<AutofacServiceProvider>();
        host.Services.Should().BeOfType<AutofacServiceProvider>();
        await using var scope = shop.Services.CreateAsyncScope();
        (scope.ServiceProvider.GetService<IDbContextFactory<ShopContext>>() is not null).Should().Be(contextFactory);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OData_reads_products_under_Autofac(bool contextFactory)
    {
        await using var shop = await ShopFactory.StartAsync(container: TestContainer.Autofac, contextFactory: contextFactory);

        var response = await shop.Client().GetAsync("/odata/Products", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        json.RootElement.GetProperty("value").EnumerateArray().Select(p => p.GetProperty("Name").GetString())
            .Should().Equal("Hammer", "Saw");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OData_inserts_a_product_under_Autofac(bool contextFactory)
    {
        await using var shop = await ShopFactory.StartAsync(container: TestContainer.Autofac, contextFactory: contextFactory);

        using var body = new StringContent("""{"Name":"Chisel","Price":5,"CategoryId":1}""", Encoding.UTF8, "application/json");
        var response = await shop.Client().PostAsync("/odata/Products", body, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        json.RootElement.GetProperty("Name").GetString().Should().Be("Chisel");
        json.RootElement.GetProperty("TenantId").GetInt32().Should().Be(1, "the tenant stamp ran");
        var id = json.RootElement.GetProperty("Id").GetInt32();
        response.Headers.Location!.ToString().Should().EndWith($"/odata/Products({id})");
        await using var scope = shop.Services.CreateAsyncScope();
        var row = await scope.ServiceProvider.GetRequiredService<ShopContext>().Products.AsNoTracking().SingleAsync(p => p.Id == id, Ct);
        row.Name.Should().Be("Chisel");
        row.TenantId.Should().Be(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GraphQL_operations_share_the_context_only_without_a_context_factory_under_Autofac(bool contextFactory)
    {
        await using var host = await GraphQLTestHost.StartAsync(
            schema: s => s.AddTypeExtension<ParallelTests.LockField>(),
            factory: contextFactory,
            container: TestContainer.Autofac);

        var response = await host.Client().QueryAsync(
            "{ a: products { nodes { id } } b: categories { nodes { id } } sharesContext }",
            cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        response.Data.GetProperty("a").GetProperty("nodes").GetArrayLength().Should().Be(2);
        response.Data.GetProperty("b").GetProperty("nodes").GetArrayLength().Should().Be(2);
        response.Data.GetProperty("sharesContext").GetBoolean().Should().Be(!contextFactory);
    }
}

/// <summary>
/// <see cref="ReadTests"/> under Autofac, with the plain context registration: a request's operations share its
/// context and run one at a time.
/// </summary>
public sealed class AutofacReadTests : ReadTests
{
    protected override TestContainer Container => TestContainer.Autofac;
}

/// <summary>
/// <see cref="ReadTests"/> under Autofac with an <c>IDbContextFactory</c>: every operation gets its own context.
/// </summary>
public sealed class AutofacContextFactoryReadTests : ReadTests
{
    protected override TestContainer Container => TestContainer.Autofac;

    protected override bool ContextFactory => true;
}

/// <summary>
/// <see cref="NestingTests"/> under Autofac, with the plain context registration.
/// </summary>
public sealed class AutofacNestingTests : NestingTests
{
    protected override TestContainer Container => TestContainer.Autofac;
}

/// <summary>
/// <see cref="NestingTests"/> under Autofac with an <c>IDbContextFactory</c>.
/// </summary>
public sealed class AutofacContextFactoryNestingTests : NestingTests
{
    protected override TestContainer Container => TestContainer.Autofac;

    protected override bool ContextFactory => true;
}

/// <summary>
/// <see cref="InsertTests"/> under Autofac, with the plain context registration.
/// </summary>
public sealed class AutofacInsertTests : InsertTests
{
    protected override TestContainer Container => TestContainer.Autofac;
}

/// <summary>
/// <see cref="InsertTests"/> under Autofac with an <c>IDbContextFactory</c>.
/// </summary>
public sealed class AutofacContextFactoryInsertTests : InsertTests
{
    protected override TestContainer Container => TestContainer.Autofac;

    protected override bool ContextFactory => true;
}

/// <summary>
/// <see cref="ActionFieldTests"/> under Autofac, with the plain context registration.
/// </summary>
public sealed class AutofacActionFieldTests : ActionFieldTests
{
    protected override TestContainer Container => TestContainer.Autofac;
}

/// <summary>
/// <see cref="ActionFieldTests"/> under Autofac with an <c>IDbContextFactory</c>: every action gets its own context.
/// </summary>
public sealed class AutofacContextFactoryActionFieldTests : ActionFieldTests
{
    protected override TestContainer Container => TestContainer.Autofac;

    protected override bool ContextFactory => true;
}
