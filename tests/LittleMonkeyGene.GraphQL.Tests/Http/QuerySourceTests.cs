using System.Text.Json;
using LittleMonkeyGene.Samples.Shop;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

/// <summary>
/// An entity's <see cref="IQuerySource{T}"/> over GraphQL: it starts the root list, its total count and the lookup, and
/// the entities reached through a navigation come from the navigation. The source here restricts rows, which a source
/// must never do, only to make visible where each read starts.
/// </summary>
public sealed class QuerySourceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task List_and_lookup_start_from_the_source()
    {
        await using var host = await StartAsync<PricedOverFifteen>();

        var response = await host.Client(tenant: "1").QueryAsync(
            """
            {
              products(order: [{ name: ASC }]) { totalCount nodes { name category { name } } }
              hammer: product(id: 1) { name }
              saw: product(id: 2) { name }
              categories(where: { id: { eq: 1 } }) { nodes { products { name } } }
            }
            """,
            cancellationToken: Ct);

        // Tenant 1 sees the hammer and the saw through the filters; the source starts from the saw alone.
        response.ErrorList.Should().BeEmpty();
        var products = response.Data.GetProperty("products");
        products.GetProperty("totalCount").GetInt32().Should().Be(1);
        ReadTests.Nodes(response.Data, "products").Select(n => n.GetProperty("name").GetString()).Should().Equal("Saw");
        ReadTests.Nodes(response.Data, "products").Single().GetProperty("category").GetProperty("name").GetString().Should().Be("Tools");
        response.Data.GetProperty("hammer").ValueKind.Should().Be(JsonValueKind.Null);
        response.Data.GetProperty("saw").GetProperty("name").GetString().Should().Be("Saw");

        // The products of a category come from the navigation, which the products' source does not start.
        ReadTests.Nodes(response.Data, "categories").Single().GetProperty("products").EnumerateArray()
            .Select(p => p.GetProperty("name").GetString()).Should().BeEquivalentTo("Hammer", "Saw");
    }

    [Fact]
    public async Task Source_over_another_context_is_INTERNAL_and_logged_naming_the_source()
    {
        await using var host = await StartAsync<ForeignContextSource>();

        var response = await host.Client(tenant: "1").QueryAsync("{ products { nodes { name } } }", cancellationToken: Ct);

        // The message names the source in the log only; the client gets the generic answer.
        response.ErrorCodes.Should().Equal("INTERNAL");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be("The server could not process the request.");
        response.Data.GetProperty("products").ValueKind.Should().Be(JsonValueKind.Null);
        var logged = host.Logs.Entries.Should().ContainSingle(e => e.Category == "LittleMonkeyGene.GraphQL" && e.Level == LogLevel.Error).Subject;
        logged.Message.Should().Be("GraphQL field products failed");
        logged.Exception.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be(
            "The query source ForeignContextSource of Product returned a query that does not run on the operation's DbContext; start it from ReadContext.DbContext.");
    }

    private static Task<GraphQLTestHost> StartAsync<TSource>()
        where TSource : class, IQuerySource<Product>
        => GraphQLTestHost.StartAsync(products: p => p.Source<TSource>(), services: s => s.AddScoped<TSource>());

    /// <summary>
    /// Starts reads of products from those that cost more than 15.
    /// </summary>
    private sealed class PricedOverFifteen : IQuerySource<Product>
    {
        public IQueryable<Product> Source(ReadContext context) => context.DbContext.Set<Product>().Where(p => p.Price > 15);
    }

    /// <summary>
    /// Returns a query over a context of its own, which the core refuses before it runs.
    /// </summary>
    private sealed class ForeignContextSource(DbContextOptions<ShopContext> options) : IQuerySource<Product>, IDisposable
    {
        private readonly ShopContext _foreign = new(options);

        public IQueryable<Product> Source(ReadContext context) => _foreign.Products;

        public void Dispose() => _foreign.Dispose();
    }
}
