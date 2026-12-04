using System.Linq.Expressions;
using System.Security.Claims;
using LittleMonkeyGene.OData.Tests.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.OData.Tests.Query;

/// <summary>
/// The shop on SQLite in memory, read through the in-process API with both navigations registered, a filter that
/// hides the category <c>Hidden</c> and one that hides the product <c>Secret</c>. The same rows are available as
/// objects, linked both ways, for running predicates in memory.
/// </summary>
internal sealed class FilterDatabase : IAsyncDisposable
{
    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity([new Claim("sub", "user")], "test"));

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly List<string> _commands = [];

    private FilterDatabase(SqliteConnection connection, ServiceProvider provider, List<string> commands)
    {
        _connection = connection;
        _provider = provider;
        _commands = commands;
    }

    public static IReadOnlyList<Category> Categories { get; } = CreateCategories();

    public static IReadOnlyList<Product> Products { get; } = [.. Categories.SelectMany(c => c.Products).OrderBy(p => p.Id)];

    /// <summary>
    /// Gets the SQL commands run so far.
    /// </summary>
    public IReadOnlyList<string> Commands
    {
        get
        {
            lock (_commands)
            {
                return [.. _commands];
            }
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<FilterDatabase> CreateAsync()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(Ct);
        var commands = new List<string>();

        var services = new ServiceCollection();
        services.AddDbContext<ShopContext>(o => o
            .UseSqlite(connection)
            .LogTo(
                message =>
                {
                    lock (commands)
                    {
                        commands.Add(message);
                    }
                },
                [RelationalEventId.CommandExecuted]));
        services.AddScoped<HideCategory>();
        services.AddScoped<HideProduct>();
        services.AddSingleton(new ApiModelBuilder()
            .Entity<Category>("Categories", c => c.Filter<HideCategory>())
            .Entity<Product>("Products", p => p.Filter<HideProduct>())
            .Collection<Category, Product>("Products", c => c.Products)
            .Reference<Product, Category>("Category", p => p.Category)
            .Build());
        services.AddInProcessApi<ShopContext>();
        var provider = services.BuildServiceProvider();

        await using (var scope = provider.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ShopContext>();
            await context.Database.EnsureCreatedAsync(Ct);
            foreach (var category in CreateCategories())
            {
                context.Categories.Add(category);
            }

            await context.SaveChangesAsync(Ct);
        }

        lock (commands)
        {
            commands.Clear();
        }

        return new FilterDatabase(connection, provider, commands);
    }

    public async Task<IReadOnlyList<T>> QueryAsync<T>(Expression<Func<T, bool>> predicate)
        where T : class
    {
        var result = await _provider.GetRequiredService<IApi<ShopContext>>().For(User).Query<T>().Where(predicate).ToListAsync(Ct);
        result.IsSuccess.Should().BeTrue(result.Problem?.ToString());
        return result.Value;
    }

    public async Task<IReadOnlyList<string>> Names(Expression<Func<Product, bool>> predicate)
        => [.. (await QueryAsync(predicate)).Select(p => p.Name)];

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private static List<Category> CreateCategories()
    {
        var tools = new Category { Id = 1, Name = "Tools" };
        var garden = new Category { Id = 2, Name = "Garden" };
        var hidden = new Category { Id = 3, Name = "Hidden" };
        var empty = new Category { Id = 4, Name = "Empty" };
        Add(tools, new Product { Id = 1, Name = "Saw", Price = 20, Status = ProductStatus.Active, Stock = 5, Rating = 0.1f });
        Add(tools, new Product { Id = 2, Name = "Hammer", Price = 30, Status = ProductStatus.Retired, Stock = null, Rating = 0.5f });
        Add(garden, new Product { Id = 3, Name = "Rake", Price = 4.5, Status = ProductStatus.Active, Stock = 0, Discontinued = true });
        Add(hidden, new Product { Id = 4, Name = "Mower", Price = 200, Status = ProductStatus.Active, Stock = 1 });
        Add(garden, new Product { Id = 5, Name = "Secret", Price = 500, Status = ProductStatus.Retired, Stock = 2 });
        return [tools, garden, hidden, empty];

        static void Add(Category category, Product product)
        {
            product.Category = category;
            product.CategoryId = category.Id;
            product.Created = new DateTimeOffset(2026, 1, product.Id, 0, 0, 0, TimeSpan.Zero);
            category.Products.Add(product);
        }
    }

    private sealed class HideCategory : IFilter<Category>
    {
        public Expression<Func<Category, bool>> Filter(ReadContext context) => c => c.Name != "Hidden";
    }

    private sealed class HideProduct : IFilter<Product>
    {
        public Expression<Func<Product, bool>> Filter(ReadContext context) => p => p.Name != "Secret";
    }
}
