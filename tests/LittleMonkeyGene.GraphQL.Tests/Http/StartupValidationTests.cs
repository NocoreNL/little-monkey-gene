using System.ComponentModel.DataAnnotations.Schema;
using System.Net;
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

    private static IReadOnlyList<GraphQLEntitySet> Sets { get; } =
    [
        new GraphQLEntitySet<Category>(
            "Categories",
            () => new Category(),
            () => new Category(),
            [
                new GraphQLProperty<Category, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new GraphQLProperty<Category, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
            ],
            [new GraphQLCollection<Category, Product>("Products", e => e.Products, e => e.Products)]),
        new GraphQLEntitySet<Product>(
            "Products",
            () => new Product(),
            () => new Product(),
            [
                new GraphQLProperty<Product, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new GraphQLProperty<Product, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
                new GraphQLProperty<Product, int>("CategoryId", e => e.CategoryId, e => e.CategoryId, (e, v) => e.CategoryId = v),
            ],
            [new GraphQLReference<Product, Category>("Category", e => e.Category, e => e.Category)]),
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

    private static WebApplication Build(Action<ApiModelBuilder> navigations)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        var model = new ApiModelBuilder()
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", _ => { });
        navigations(model);
        builder.Services.AddSingleton(model.Build());
        builder.Services.AddInProcessApi<WaresContext>();
        builder.Services.AddDbContext<WaresContext>(o => o.UseSqlite("Data Source=:memory:"));
        builder.Services.AddGraphQLApi<WaresContext>(() => Sets);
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
}
