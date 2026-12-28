using System.ComponentModel.DataAnnotations.Schema;
using System.Net;
using LittleMonkeyGene.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene.OData.Tests.Http;

/// <summary>
/// Checks that the host does not start when the hook table does not match the EF Core model of the context.
/// </summary>
public sealed class StartupValidationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        new EntitySetEntry<Category>(
            "Categories",
            () => new Category(),
            null,
            [
                new PropertyEntry<Category, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Category, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
            ],
            [
                new CollectionEntry<Category, Product>("Products", e => e.Products, e => e.Products),
            ]),
        new EntitySetEntry<Product>(
            "Products",
            () => new Product(),
            null,
            [
                new PropertyEntry<Product, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Product, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
                new PropertyEntry<Product, int>("CategoryId", e => e.CategoryId, e => e.CategoryId, (e, v) => e.CategoryId = v),
            ],
            [
                new ReferenceEntry<Product, Category>("Category", e => e.Category, e => e.Category),
            ]),
    ];

    [Fact]
    public async Task Host_does_not_start_when_the_model_registers_a_navigation_the_ef_model_lacks()
    {
        await using var app = Build(model => model.Collection<Category, Product>("Wares", c => c.Wares));

        var start = () => app.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowAsync<ApiModelValidationException>())
            .WithMessage("*Category.Wares is not a navigation in the model.*");
    }

    [Fact]
    public async Task Host_starts_when_the_model_matches_the_ef_model()
    {
        await using var app = Build(model => model
            .Collection<Category, Product>("Products", c => c.Products)
            .Reference<Product, Category>("Category", p => p.Category));

        await app.StartAsync(TestContext.Current.CancellationToken);

        using var client = app.GetTestClient();
        var response = await client.GetAsync("/odata", Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Only_the_namespaces_of_the_endpoints_are_built_at_start()
    {
        await using var app = Build(MatchingNavigations, "Contoso.Wares");

        await app.StartAsync(Ct);

        app.Services.GetRequiredService<ODataService<WaresContext>>().BuiltNamespaces.Should().Equal("Contoso.Wares");
    }

    [Fact]
    public async Task A_Startup_style_host_builds_the_namespace_of_an_endpoint_mapped_at_start()
    {
        using var host = BuildStartupStyle(MatchingNavigations, "Contoso.Wares");

        await host.StartAsync(Ct);

        try
        {
            host.Services.GetRequiredService<ODataService<WaresContext>>().BuiltNamespaces.Should().Equal("Contoso.Wares");
            var metadata = await host.GetTestClient().GetStringAsync("/odata/$metadata", Ct);
            metadata.Should().Contain("<Schema Namespace=\"Contoso.Wares\"");
        }
        finally
        {
            await host.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task A_Startup_style_host_does_not_start_when_the_model_registers_a_navigation_the_ef_model_lacks()
    {
        using var host = BuildStartupStyle(model => model.Collection<Category, Product>("Wares", c => c.Wares), "Contoso.Wares");

        var start = () => host.StartAsync(Ct);

        (await start.Should().ThrowAsync<ApiModelValidationException>())
            .WithMessage("*Category.Wares is not a navigation in the model.*");
    }

    [Fact]
    public async Task AddOData_without_the_API_fails_at_start_naming_AddApi()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();

        // Model only: no query reaches the database, so the provider does not matter.
        builder.Services.AddDbContext<WaresContext>(o => o.UseSqlite("Data Source=:memory:"));
        builder.Services.AddOData<WaresContext>();
        await using var app = builder.Build();

        var start = () => app.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowAsync<InvalidOperationException>())
            .WithMessage("*Add*Api()*");
    }

    [Fact]
    public async Task AddOData_without_the_API_names_the_generated_method_of_a_nested_context()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();

        // Model only: no query reaches the database, so the provider does not matter.
        builder.Services.AddDbContext<NestedDb>(o => o.UseSqlite("Data Source=:memory:"));
        builder.Services.AddOData<NestedDb>();
        await using var app = builder.Build();

        var start = () => app.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowAsync<InvalidOperationException>())
            .WithMessage("*AddStartupValidationTests_NestedDbApi()*");
    }

    [Fact]
    public async Task AddOData_builds_the_sets_from_the_entity_table()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddTestModel<WaresContext>(b => b
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", _ => { })
            .Collection<Category, Product>("Products", c => c.Products)
            .Reference<Product, Category>("Category", p => p.Category));
        builder.Services.AddSingleton(new EntityTable<WaresContext>(static () =>
        [
            new EntitySetEntry<Category>(
                "Categories",
                () => new Category(),
                () => new Category(),
                [
                    new PropertyEntry<Category, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                    new PropertyEntry<Category, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
                ],
                [
                    new CollectionEntry<Category, Product>("Products", e => e.Products, e => e.Products),
                ]),
            new EntitySetEntry<Product>(
                "Products",
                () => new Product(),
                () => new Product(),
                [
                    new PropertyEntry<Product, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                    new PropertyEntry<Product, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
                    new PropertyEntry<Product, int>("CategoryId", e => e.CategoryId, e => e.CategoryId, (e, v) => e.CategoryId = v),
                ],
                [
                    new ReferenceEntry<Product, Category>("Category", e => e.Category, e => e.Category),
                ]),
        ]));

        // Model only: no query reaches the database, so the provider does not matter.
        builder.Services.AddDbContext<WaresContext>(o => o.UseSqlite("Data Source=:memory:"));
        builder.Services.AddOData<WaresContext>();
        await using var app = builder.Build();
        app.MapOData<WaresContext>("odata");

        await app.StartAsync(TestContext.Current.CancellationToken);

        using var client = app.GetTestClient();
        var metadata = await client.GetStringAsync("/odata/$metadata", Ct);
        metadata.Should().Contain("Name=\"Categories\"").And.Contain("NavigationProperty Name=\"Category\"");
    }

    private static WebApplication Build(Action<ApiModelBuilder> navigations, string? edmNamespace = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        AddWares(builder.Services, navigations);
        var app = builder.Build();
        app.MapOData<WaresContext>("odata", configure: o => o.Namespace = edmNamespace);
        return app;
    }

    // A host as a Startup class builds it: MapOData runs in Configure, which the web host runs when it starts, after
    // the hosted services registered before it, the schema startup among them.
    private static IHost BuildStartupStyle(Action<ApiModelBuilder> navigations, string edmNamespace)
        => new HostBuilder()
            .ConfigureLogging(l => l.ClearProviders())
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureServices(services =>
                {
                    services.AddRouting();
                    AddWares(services, navigations);
                })
                .Configure(app => app
                    .UseRouting()
                    .UseEndpoints(endpoints => endpoints.MapOData<WaresContext>("odata", configure: o => o.Namespace = edmNamespace))))
            .Build();

    private static void AddWares(IServiceCollection services, Action<ApiModelBuilder> navigations)
    {
        var model = ApiModelBuilder.For<WaresContext>()
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", _ => { });
        navigations(model);
        services.AddTestModel<WaresContext>(model.Build());

        // Model only: no query reaches the database, so the provider does not matter.
        services.AddDbContext<WaresContext>(o => o.UseSqlite("Data Source=:memory:"));
        services.AddOData<WaresContext>(() => Entries);
    }

    private static void MatchingNavigations(ApiModelBuilder model)
        => model
            .Collection<Category, Product>("Products", c => c.Products)
            .Reference<Product, Category>("Category", p => p.Category);

    public class Category
    {
        public int Id { get; set; }

        public string Name { get; set; } = string.Empty;

        public List<Product> Products { get; set; } = [];

        /// <summary>
        /// Gets or sets the products on display, which are not in the EF Core model.
        /// </summary>
        [NotMapped]
        public List<Product> Wares { get; set; } = [];
    }

    public class Product
    {
        public int Id { get; set; }

        public string Name { get; set; } = string.Empty;

        public int CategoryId { get; set; }

        public Category Category { get; set; } = null!;
    }

    public class WaresContext(DbContextOptions<WaresContext> options) : DbContext(options)
    {
        public DbSet<Category> Categories => Set<Category>();

        public DbSet<Product> Products => Set<Product>();
    }

    /// <summary>
    /// A context nested in the test class, whose generated names carry the name of the class.
    /// </summary>
    public class NestedDb(DbContextOptions<NestedDb> options) : DbContext(options)
    {
    }
}
