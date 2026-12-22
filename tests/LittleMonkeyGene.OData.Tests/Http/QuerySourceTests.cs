using System.Net;
using System.Text.Json;
using LittleMonkeyGene.OData.Tests.Models;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene.OData.Tests.Http;

/// <summary>
/// An entity's <see cref="IQuerySource{T}"/> over OData: it starts the set's lists, counts and lookups, and the entity
/// reached through a navigation comes from the navigation. The sources here restrict rows, which a source must never
/// do, only to make visible where each read starts. The parent of a nested path is a top-level read of its own set.
/// </summary>
public sealed class QuerySourceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task List_count_and_expand_start_from_the_source()
    {
        await using var host = await StartAsync<PricedOverNine>();

        var list = await host.Client.GetAsync("/odata/Products?$count=true&$expand=Category&$orderby=Name", Ct);
        var count = await host.Client.GetStringAsync("/odata/Products/$count", Ct);
        var filtered = await host.Client.GetAsync("/odata/Products?$filter=Price gt 15&$count=true", Ct);
        var outside = await host.Client.GetAsync("/odata/Products(3)", Ct);
        var expanded = await host.Client.GetAsync("/odata/Categories(1)?$expand=Products($count=true;$orderby=Name)", Ct);
        var navigated = await host.Client.GetStringAsync("/odata/Categories(1)/Products/$count", Ct);

        // $count and the list count and list the same rows: those the source starts from, through the filters.
        list.StatusCode.Should().Be(HttpStatusCode.OK, await list.Content.ReadAsStringAsync(Ct));
        using (var json = await Json(list))
        {
            var items = json.RootElement.GetProperty("value").EnumerateArray().ToList();
            items.Select(i => i.GetProperty("Name").GetString()).Should().Equal("Hammer", "Saw");
            items.Select(i => i.GetProperty("Category").GetProperty("Name").GetString()).Should().Equal("Tools", "Tools");
            json.RootElement.GetProperty("@odata.count").GetInt32().Should().Be(2);
        }

        count.Should().Be("2");
        using (var json = await Json(filtered))
        {
            json.RootElement.GetProperty("value").EnumerateArray().Select(i => i.GetProperty("Name").GetString()).Should().Equal("Saw");
            json.RootElement.GetProperty("@odata.count").GetInt32().Should().Be(1);
        }

        outside.StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Products reached from a category come from the navigation, which the products' source does not start.
        expanded.StatusCode.Should().Be(HttpStatusCode.OK, await expanded.Content.ReadAsStringAsync(Ct));
        using (var json = await Json(expanded))
        {
            json.RootElement.GetProperty("Products").EnumerateArray().Select(i => i.GetProperty("Name").GetString())
                .Should().Equal("Hammer", "Nail", "Saw");
            json.RootElement.GetProperty("Products@odata.count").GetInt32().Should().Be(3);
        }

        navigated.Should().Be("3");
    }

    [Fact]
    public async Task Parent_of_a_nested_path_starts_from_its_source()
    {
        await using var host = await StartAsync(
            categories: c => c.Source<NotGarden>(),
            services: s => s.AddScoped<NotGarden>());

        var hiddenParent = await host.Client.GetAsync("/odata/Categories(2)/Products", Ct);
        var hiddenCount = await host.Client.GetAsync("/odata/Categories(2)/Products/$count", Ct);
        var children = await host.Client.GetAsync("/odata/Categories(1)/Products?$orderby=Name", Ct);
        var child = await host.Client.GetAsync("/odata/Categories(1)/Products(3)", Ct);
        var reached = await host.Client.GetAsync("/odata/Products(4)/Category", Ct);

        // The parent of Categories(k)/Products is a top-level read of the categories and starts from their source, so a
        // category the source leaves out answers 404 like a missing one; the products come from the navigation.
        hiddenParent.StatusCode.Should().Be(HttpStatusCode.NotFound);
        hiddenCount.StatusCode.Should().Be(HttpStatusCode.NotFound);
        children.StatusCode.Should().Be(HttpStatusCode.OK, await children.Content.ReadAsStringAsync(Ct));
        using (var json = await Json(children))
        {
            json.RootElement.GetProperty("value").EnumerateArray().Select(i => i.GetProperty("Name").GetString())
                .Should().Equal("Hammer", "Nail", "Saw");
        }

        child.StatusCode.Should().Be(HttpStatusCode.OK);

        // At the end of a navigation the category comes from the navigation, so the source does not hide it there.
        reached.StatusCode.Should().Be(HttpStatusCode.OK, await reached.Content.ReadAsStringAsync(Ct));
        using (var json = await Json(reached))
        {
            json.RootElement.GetProperty("Name").GetString().Should().Be("Garden");
        }
    }

    [Fact]
    public async Task Function_result_with_expand_is_read_from_the_set_not_its_source()
    {
        // What a function returns is read again from the set, by key, as without $expand: the source starts reads of
        // the set, not the read of a result. The function reads the database directly, so it returns the nail, which
        // the source leaves out.
        await using var host = await StartAsync(
            products: p => p.Source<PricedOverNine>(),
            services: s => s.AddScoped<PricedOverNine>().AddScoped<AllProducts>(),
            model: m => m.Function<AllProducts, NoArgs, IReadOnlyList<Product>>("AllProducts"),
            operations: [new OperationEntry<NoArgs>("AllProducts", typeof(AllProducts), null, [], [], false, _ => NoArgs.Value)]);

        var response = await host.Client.GetAsync("/odata/AllProducts()?$expand=Category", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        using var json = await Json(response);
        var items = json.RootElement.GetProperty("value").EnumerateArray().ToList();
        items.Select(i => i.GetProperty("Name").GetString()).Should().Equal("Hammer", "Saw", "Nail", "Rake");
        items.Select(i => i.GetProperty("Category").GetProperty("Name").GetString()).Should().Equal("Tools", "Tools", "Tools", "Garden");
    }

    [Fact]
    public async Task Source_over_another_context_is_500_and_logged_naming_the_source()
    {
        await using var host = await StartAsync<ForeignContextSource>();

        var response = await host.Client.GetAsync("/odata/Products", Ct);

        // The message names the source in the log only; the client gets the generic answer.
        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        (await response.Content.ReadAsStringAsync(Ct)).Should().NotContain(nameof(ForeignContextSource)).And.NotContain("Hammer");
        host.Logs.Entries.Should().ContainSingle(e => e.Category == "LittleMonkeyGene.OData" && e.Level == LogLevel.Error)
            .Which.Should().Match<LogEntry>(e => e.Message == "OData request GET /odata/Products failed."
                && e.Exception is InvalidOperationException
                && e.Exception.Message == "The query source ForeignContextSource of Product returned a query that does not run on the operation's DbContext; start it from ReadContext.DbContext.");
    }

    private static Task<ODataTestHost> StartAsync<TSource>()
        where TSource : class, IQuerySource<Product>
        => StartAsync(products: p => p.Source<TSource>(), services: s => s.AddScoped<TSource>());

    private static async Task<ODataTestHost> StartAsync(
        Action<EntityBuilder<Category>>? categories = null,
        Action<EntityBuilder<Product>>? products = null,
        Action<IServiceCollection>? services = null,
        Action<ApiModelBuilder>? model = null,
        IReadOnlyList<OperationEntry>? operations = null)
    {
        var host = await ODataTestHost.StartAsync(
            model: m =>
            {
                m.Collection<Category, Product>("Products", c => c.Products).Reference<Product, Category>("Category", p => p.Category);
                model?.Invoke(m);
            },
            categories: categories,
            products: products,
            operations: operations,
            services: services);
        await using var scope = host.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ShopContext>();
        context.Categories.AddRange(new Category { Id = 1, Name = "Tools" }, new Category { Id = 2, Name = "Garden" });
        context.Products.AddRange(
            new Product { Id = 1, Name = "Hammer", Price = 10, CategoryId = 1 },
            new Product { Id = 2, Name = "Saw", Price = 20, CategoryId = 1 },
            new Product { Id = 3, Name = "Nail", Price = 1, CategoryId = 1 },
            new Product { Id = 4, Name = "Rake", Price = 8, CategoryId = 2 });
        await context.SaveChangesAsync(Ct);
        return host;
    }

    private static async Task<JsonDocument> Json(HttpResponseMessage response)
        => await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);

    /// <summary>
    /// Starts reads of products from those that cost more than 9.
    /// </summary>
    private sealed class PricedOverNine : IQuerySource<Product>
    {
        public IQueryable<Product> Source(ReadContext context) => context.DbContext.Set<Product>().Where(p => p.Price > 9);
    }

    /// <summary>
    /// A function returning every product in key order, read from the database past the API, so that it returns
    /// products a source leaves out.
    /// </summary>
    private sealed class AllProducts(ShopContext db) : IFunction<NoArgs, IReadOnlyList<Product>>
    {
        public IReadOnlyList<Product> Invoke(NoArgs args, FunctionContext context) => [.. db.Products.OrderBy(p => p.Id)];
    }

    /// <summary>
    /// Starts reads of categories from all but the garden.
    /// </summary>
    private sealed class NotGarden : IQuerySource<Category>
    {
        public IQueryable<Category> Source(ReadContext context) => context.DbContext.Set<Category>().Where(c => c.Name != "Garden");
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
