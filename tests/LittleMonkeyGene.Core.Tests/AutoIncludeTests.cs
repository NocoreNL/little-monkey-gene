using System.Linq.Expressions;
using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Shop;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

/// <summary>
/// A navigation the model auto-includes would be loaded past the filters and the read authorization of its target;
/// the library's reads never load one.
/// </summary>
public sealed class AutoIncludeTests : IDisposable
{
    private const int Hammer = 1;

    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity([new Claim("sub", "user")], "test"));

    private readonly TestDatabase _database = TestDatabase.Create();
    private readonly List<ServiceProvider> _providers = [];
    private readonly Seen _seen = new();

    public AutoIncludeTests()
    {
        using var context = NewContext();
        context.Database.EnsureCreated();
        var tools = new Category { Name = "Tools" };
        tools.Products.Add(new Product { Name = "Hammer", TenantId = 1, Price = 10 });
        context.Categories.Add(tools);
        context.SaveChanges();
        _database.ResetKeySequences(context);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        foreach (var provider in _providers)
        {
            provider.Dispose();
        }

        _database.Dispose();
    }

    [Fact]
    public async Task Model_auto_includes_the_category_outside_the_library()
    {
        await using var context = NewContext();

        var hammer = await context.Products.SingleAsync(p => p.Id == Hammer, Ct);

        hammer.Category.Should().NotBeNull();
    }

    [Fact]
    public async Task In_process_read_does_not_load_an_auto_included_navigation()
    {
        var products = await Caller().Query<Product>().ToListAsync(Ct);

        products.Value.Should().ContainSingle().Which.Category.Should().BeNull();
    }

    [Fact]
    public async Task Operation_entity_result_does_not_load_an_auto_included_navigation()
    {
        var result = await Invoke("ById", null, new IdArgs(Hammer));

        var hammer = result.Value.Value.Should().BeOfType<Product>().Subject;
        hammer.Name.Should().Be("Hammer");
        hammer.Category.Should().BeNull();
    }

    [Fact]
    public async Task Located_target_of_a_bound_operation_does_not_load_an_auto_included_navigation()
    {
        var function = await Invoke("Peek", typeof(Product), NoArgs.Value, c => c with { Key = Hammer });
        var action = await Invoke("Touch", typeof(Product), NoArgs.Value, c => c with { Key = Hammer });

        function.IsSuccess.Should().BeTrue();
        action.IsSuccess.Should().BeTrue();
        _seen.Categories.Should().Equal("Peek: none", "Touch: none");
    }

    [Fact]
    public async Task Collection_of_a_bound_operation_does_not_load_an_auto_included_navigation()
    {
        var action = await Invoke("TouchAll", typeof(Product), NoArgs.Value);

        action.IsSuccess.Should().BeTrue();
        _seen.Categories.Should().Equal("TouchAll: none");
    }

    [Fact]
    public async Task Composable_function_result_does_not_load_an_auto_included_navigation()
    {
        var api = (IOperationCaller)Caller();

        var products = await api.Compose<Product>(new OperationCall(api.Model.FindOperation("All", null)!, NoArgs.Value))
            .ToListAsync(Ct);

        products.Value.Should().ContainSingle().Which.Category.Should().BeNull();
    }

    private Task<ApiResult<OperationOutcome>> Invoke(
        string name,
        Type? boundType,
        object args,
        Func<OperationCall, OperationCall>? configure = null)
    {
        var api = (IOperationCaller)Caller();
        var call = new OperationCall(api.Model.FindOperation(name, boundType)!, args);
        return api.InvokeAsync(configure is null ? call : configure(call), Ct);
    }

    private ApiCaller<AutoIncludeContext> Caller()
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => NewContext());
        services.AddScoped<HideCategories>();
        services.AddScoped<ById>();
        services.AddScoped<Peek>();
        services.AddScoped<Touch>();
        services.AddScoped<TouchAll>();
        services.AddScoped<All>();
        services.AddSingleton(_seen);
        services.AddSingleton(new ApiModelBuilder()
            .Entity<Category>("Categories", c => c.Filter<HideCategories>())
            .Entity<Product>("Products", _ => { })
            .Reference<Product, Category>("Category", p => p.Category)
            .Function<ById, IdArgs, Product>("ById")
            .BoundFunction<Peek, Product, NoArgs, bool>("Peek")
            .BoundAction<Touch, Product, NoArgs, NoResult>("Touch")
            .CollectionAction<TouchAll, Product, NoArgs, NoResult>("TouchAll")
            .Function<All, NoArgs, IQueryable<Product>>("All")
            .Build());
        services.AddInProcessApi<AutoIncludeContext>();
        var provider = services.BuildServiceProvider();
        _providers.Add(provider);
        return provider.GetRequiredService<IApi<AutoIncludeContext>>().For(User);
    }

    private AutoIncludeContext NewContext()
        => new(_database.Use(new DbContextOptionsBuilder<AutoIncludeContext>(), sharedConnection: true).Options);

    public sealed class AutoIncludeContext(DbContextOptions<AutoIncludeContext> options) : DbContext(options)
    {
        public DbSet<Category> Categories => Set<Category>();

        public DbSet<Product> Products => Set<Product>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Product>().Navigation(p => p.Category).AutoInclude();
    }

    private sealed record IdArgs(int Id);

    private sealed class Seen
    {
        public List<string> Categories { get; } = [];
    }

    private sealed class HideCategories : IFilter<Category>
    {
        public Expression<Func<Category, bool>> Filter(ReadContext context) => _ => false;
    }

    private sealed class ById : IFunction<IdArgs, Product>
    {
        public Product Invoke(IdArgs args, FunctionContext context) => new() { Id = args.Id };
    }

    private sealed class All : IFunction<NoArgs, IQueryable<Product>>
    {
        public IQueryable<Product> Invoke(NoArgs args, FunctionContext context) => context.Query.Set<Product>();
    }

    private sealed class Peek(Seen seen) : IBoundFunction<Product, NoArgs, bool>
    {
        public bool Invoke(Product entity, NoArgs args, FunctionContext context)
        {
            seen.Categories.Add($"Peek: {entity.Category?.Name ?? "none"}");
            return true;
        }
    }

    private sealed class Touch(Seen seen) : IBoundAction<Product, NoArgs, NoResult>
    {
        public ValueTask<ApiResult<NoResult>> InvokeAsync(Product entity, NoArgs args, ActionContext context, CancellationToken cancellationToken)
        {
            seen.Categories.Add($"Touch: {entity.Category?.Name ?? "none"}");
            return ValueTask.FromResult(ApiResult<NoResult>.Success(NoResult.Value));
        }
    }

    private sealed class TouchAll(Seen seen) : ICollectionAction<Product, NoArgs, NoResult>
    {
        public async ValueTask<ApiResult<NoResult>> InvokeAsync(
            IQueryable<Product> entities,
            NoArgs args,
            ActionContext context,
            CancellationToken cancellationToken)
        {
            foreach (var product in await entities.ToListAsync(cancellationToken))
            {
                seen.Categories.Add($"TouchAll: {product.Category?.Name ?? "none"}");
            }

            return ApiResult<NoResult>.Success(NoResult.Value);
        }
    }
}
