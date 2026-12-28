using System.ComponentModel.DataAnnotations.Schema;
using System.Net;
using LittleMonkeyGene.Testing;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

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
            () => new Category(),
            [
                new PropertyEntry<Category, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Category, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
            ],
            [new CollectionEntry<Category, Product>("Products", e => e.Products, e => e.Products)]),
        new EntitySetEntry<Product>(
            "Products",
            () => new Product(),
            () => new Product(),
            [
                new PropertyEntry<Product, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Product, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
                new PropertyEntry<Product, int>("CategoryId", e => e.CategoryId, e => e.CategoryId, (e, v) => e.CategoryId = v),
            ],
            [new ReferenceEntry<Product, Category>("Category", e => e.Category, e => e.Category)]),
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
        var response = await client.QueryAsync("{ __typename }", cancellationToken: Ct);
        response.Status.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AddGraphQLApi_without_the_API_fails_at_start_naming_AddApi()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();

        // Model only: no query reaches the database, so the provider does not matter.
        builder.Services.AddDbContext<WaresContext>(o => o.UseSqlite("Data Source=:memory:"));
        builder.Services.AddGraphQLApi<WaresContext>();
        await using var app = builder.Build();

        var start = () => app.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowAsync<InvalidOperationException>())
            .WithMessage("*Add*Api()*");
    }

    [Fact]
    public async Task AddGraphQLApi_without_the_API_names_the_generated_method_of_a_nested_context()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();

        // Model only: no query reaches the database, so the provider does not matter.
        builder.Services.AddDbContext<NestedDb>(o => o.UseSqlite("Data Source=:memory:"));
        builder.Services.AddGraphQLApi<NestedDb>();
        await using var app = builder.Build();

        var start = () => app.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowAsync<InvalidOperationException>())
            .WithMessage("*AddStartupValidationTests_NestedDbApi()*");
    }

    [Fact]
    public async Task AddGraphQLApi_builds_the_sets_from_the_entity_table()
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
        builder.Services.AddInProcessApi<WaresContext>();

        // Model only: no query reaches the database, so the provider does not matter.
        builder.Services.AddDbContext<WaresContext>(o => o.UseSqlite("Data Source=:memory:"));
        builder.Services.AddGraphQLApi<WaresContext>().DisableIntrospection(false);
        await using var app = builder.Build();
        app.MapGraphQLApi<WaresContext>("graphql");

        await app.StartAsync(TestContext.Current.CancellationToken);

        using var client = app.GetTestClient();
        var response = await client.QueryAsync("""{ __type(name: "Product") { fields { name } } }""", cancellationToken: Ct);
        response.ErrorList.Should().BeEmpty();
        response.Data.GetProperty("__type").GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("name").GetString())
            .Should().Contain(["name", "category"]);
    }

    private static WebApplication Build(Action<ApiModelBuilder> navigations)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        var model = ApiModelBuilder.For<WaresContext>()
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", _ => { });
        navigations(model);
        builder.Services.AddTestModel<WaresContext>(model.Build());
        builder.Services.AddInProcessApi<WaresContext>();

        // Model only: no query reaches the database, so the provider does not matter.
        builder.Services.AddDbContext<WaresContext>(o => o.UseSqlite("Data Source=:memory:"));
        builder.Services.AddGraphQLApi<WaresContext>(() => Entries);
        var app = builder.Build();
        app.MapGraphQLApi<WaresContext>("graphql");
        return app;
    }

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
