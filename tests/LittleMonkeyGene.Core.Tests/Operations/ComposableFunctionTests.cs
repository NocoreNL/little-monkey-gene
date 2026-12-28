using System.Linq.Expressions;
using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Shop;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests.Operations;

public sealed class ComposableFunctionTests : IDisposable
{
    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity([new Claim("sub", "user")], "test"));

    private readonly ShopDb _shop = ShopDb.CreateSeeded();
    private readonly Recorder _recorder = new();
    private readonly List<ServiceProvider> _providers = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        foreach (var provider in _providers)
        {
            provider.Dispose();
        }

        _shop.Dispose();
    }

    [Fact]
    public async Task Composable_result_gets_root_filters_and_query_operators()
    {
        var caller = Caller(b => b.Function<Cheap, PriceArgs, IQueryable<Product>>("Cheap"));

        var result = await Compose(caller, "Cheap", new PriceArgs(100))
            .Where(p => !p.Discontinued)
            .OrderBy(p => p.Name)
            .ToListAsync(Ct);

        result.Value.Select(p => p.Name).Should().Equal("Hammer");
    }

    [Fact]
    public async Task Function_that_bypasses_ctx_Query_is_still_filtered()
    {
        // The operation's authorizer is the hook that runs before the body; it hands the body the operation's context.
        var caller = Caller(b => b.Function<Raw, NoArgs, IQueryable<Product>>("Raw", o => o.Authorize<CaptureDb>()));

        var result = await Compose(caller, "Raw", NoArgs.Value).OrderBy(p => p.Name).ToListAsync(Ct);

        result.Value.Select(p => p.Name).Should().Equal("Hammer", "Saw");
        _recorder.Events.Should().Equal("raw 3");
    }

    [Fact]
    public async Task Relaxed_inner_filter_does_not_relax_the_result()
    {
        var caller = Caller(
            b => b.Function<AllProducts, NoArgs, IQueryable<Product>>("AllProducts"),
            p => p.Filter<DiscontinuedInsideAllProducts>());

        var result = await Compose(caller, "AllProducts", NoArgs.Value).OrderBy(p => p.Name).ToListAsync(Ct);

        result.Value.Select(p => p.Name).Should().Equal("Hammer");
        _recorder.Events.Should().Equal("discontinued AllProducts", "discontinued none");
    }

    [Fact]
    public async Task Composable_result_honours_its_own_take_and_order()
    {
        var caller = Caller(b => b.AsyncFunction<Top2, NoArgs, IQueryable<Product>>("Top2"));

        var result = await Compose(caller, "Top2", NoArgs.Value).ToListAsync(Ct);

        result.Value.Select(p => p.Name).Should().Equal("Saw", "Hammer");
    }

    [Fact]
    public async Task Paging_an_ordered_composable_keeps_its_ordering_and_breaks_ties_by_key()
    {
        var caller = Caller(b => b.Function<ByPriceDescending, NoArgs, IQueryable<Product>>("ByPrice"));

        var second = await Compose(caller, "ByPrice", NoArgs.Value).Skip(1).Take(1).ToListAsync(Ct);
        var first = await Compose(caller, "ByPrice", NoArgs.Value).FirstOrDefaultAsync(Ct);

        second.Value.Select(p => p.Name).Should().Equal("Hammer");
        first.Value!.Name.Should().Be("Saw");
    }

    [Fact]
    public async Task Caller_ordering_replaces_the_composable_ordering()
    {
        var caller = Caller(b => b.Function<ByPriceDescending, NoArgs, IQueryable<Product>>("ByPrice"));

        var paged = await Compose(caller, "ByPrice", NoArgs.Value).OrderBy(p => p.Name).Take(1).ToListAsync(Ct);
        var first = await Compose(caller, "ByPrice", NoArgs.Value).OrderBy(p => p.Name).FirstOrDefaultAsync(Ct);

        paged.Value.Select(p => p.Name).Should().Equal("Hammer");
        first.Value!.Name.Should().Be("Hammer");
    }

    [Fact]
    public async Task Refusing_own_ordering_fails_a_self_ordered_composable_without_caller_ordering()
    {
        var caller = Caller(b => b
            .Function<ByPriceDescending, NoArgs, IQueryable<Product>>("ByPrice")
            .Function<Cheap, PriceArgs, IQueryable<Product>>("Cheap"));

        var refused = await Compose(caller, "ByPrice", NoArgs.Value).RefuseOwnOrdering("ordered itself").Where(p => p.Id > 0).Take(1).ToListAsync(Ct);
        var ordered = await Compose(caller, "ByPrice", NoArgs.Value).RefuseOwnOrdering("ordered itself").OrderBy(p => p.Name).Take(1).ToListAsync(Ct);
        var unordered = await Compose(caller, "Cheap", new PriceArgs(100)).RefuseOwnOrdering("ordered itself").Take(1).ToListAsync(Ct);

        refused.Problem.Should().Be(new Problem(ProblemKind.Invalid, "ordered itself") { IsBadArgument = true });
        ordered.Value.Select(p => p.Name).Should().Equal("Hammer");
        unordered.Value.Select(p => p.Name).Should().Equal("Hammer");
    }

    [Fact]
    public async Task Paging_a_limited_composable_pages_within_its_limit()
    {
        var caller = Caller(b => b.AsyncFunction<Top2, NoArgs, IQueryable<Product>>("Top2"));

        var result = await Compose(caller, "Top2", NoArgs.Value).Skip(1).Take(1).ToListAsync(Ct);

        result.Value.Select(p => p.Name).Should().Equal("Hammer");
    }

    [Fact]
    public async Task Composable_with_Include_is_refused()
    {
        var caller = Caller(b => b
            .Function<WithCategory, NoArgs, IQueryable<Product>>("WithCategory")
            .Function<WithCategoryByName, NoArgs, IQueryable<Product>>("WithCategoryByName"));

        foreach (var name in new[] { "WithCategory", "WithCategoryByName" })
        {
            var read = () => Compose(caller, name, NoArgs.Value).ToListAsync(Ct);

            await read.Should().ThrowAsync<InvalidOperationException>().WithMessage(
                $"The function {name} returns a query with Include; related entities are read through $expand or a projection, where their filters apply.");
        }
    }

    [Fact]
    public async Task Composable_with_IgnoreQueryFilters_is_refused()
    {
        var caller = Caller(b => b
            .Function<Unfiltered, NoArgs, IQueryable<Product>>("Unfiltered")
            .Function<UnfilteredByName, NoArgs, IQueryable<Product>>("UnfilteredByName"));

        foreach (var name in new[] { "Unfiltered", "UnfilteredByName" })
        {
            var read = () => Compose(caller, name, NoArgs.Value).ToListAsync(Ct);

            await read.Should().ThrowAsync<InvalidOperationException>().WithMessage(
                $"The function {name} returns a query with IgnoreQueryFilters; the host's query filters apply to every read of the API.");
        }
    }

    [Fact]
    public async Task Composable_rows_are_not_tracked_even_when_the_function_asks_for_tracking()
    {
        using var shared = _shop.NewContext();
        var caller = Caller(b => b.Function<Tracked, NoArgs, IQueryable<Product>>("Tracked"), shared: shared);

        var result = await Compose(caller, "Tracked", NoArgs.Value).ToListAsync(Ct);

        result.Value.Should().HaveCount(2);
        shared.ChangeTracker.Entries().Should().BeEmpty();
    }

    [Fact]
    public async Task Composable_projection_and_count_work()
    {
        var caller = Caller(b => b.Function<Cheap, PriceArgs, IQueryable<Product>>("Cheap"));
        var selection = new EntitySelection(
            SalesSelections.Create(() => new Product()),
            [SalesSelections.M((Product p) => p.Id), SalesSelections.M((Product p) => p.Name)],
            []);

        var projected = await Compose(caller, "Cheap", new PriceArgs(100)).OrderBy(p => p.Name).Project(selection).ToListAsync(Ct);
        var count = await Compose(caller, "Cheap", new PriceArgs(100)).CountAsync(Ct);

        projected.Value.Select(p => (p.Name, p.Price)).Should().Equal(("Hammer", 0d), ("Saw", 0d));
        count.Value.Should().Be(2);
    }

    [Fact]
    public async Task Composable_function_is_one_operation()
    {
        var caller = Caller(b => b.Function<Cheap, PriceArgs, IQueryable<Product>>("Cheap"));
        CountingTenantContext.Applied = 0;

        var result = await Compose(caller, "Cheap", new PriceArgs(100)).ToListAsync(Ct);

        result.Value.Should().HaveCount(2);
        CountingTenantContext.Applied.Should().Be(1);
    }

    [Fact]
    public async Task Denied_operation_fails_the_query_before_the_body()
    {
        var caller = Caller(b => b.Function<Cheap, PriceArgs, IQueryable<Product>>("Cheap", o => o.Authorize<DenyCheap>()));

        var result = await Compose(caller, "Cheap", new PriceArgs(100)).ToListAsync(Ct);

        result.IsSuccess.Should().BeFalse();
        result.Problem!.Message.Should().Be("Not cheap");
        _recorder.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task Denied_type_the_body_touched_fails_the_query()
    {
        var caller = Caller(
            b => b.Function<CheapWithCategories, PriceArgs, IQueryable<Product>>("Cheap"),
            category: c => c.Authorize<DenyCategories>());

        var result = await Compose(caller, "Cheap", new PriceArgs(100)).ToListAsync(Ct);

        result.Problem!.Message.Should().Be("No categories for you");
    }

    [Fact]
    public void Compose_refuses_a_function_that_is_not_composable_or_of_another_type()
    {
        var api = (IOperationCaller)Caller(b => b
            .Function<Cheap, PriceArgs, IQueryable<Product>>("Cheap")
            .Function<CountCheap, PriceArgs, int>("CountCheap"));
        var cheap = new OperationCall(api.Model.FindOperation("Cheap", null)!, new PriceArgs(1));
        var count = new OperationCall(api.Model.FindOperation("CountCheap", null)!, new PriceArgs(1));

        api.Invoking(a => a.Compose<Product>(count)).Should().Throw<ArgumentException>();
        api.Invoking(a => a.Compose<Category>(cheap)).Should().Throw<ArgumentException>();
    }

    private static ApiQuery<Product> Compose(ApiCaller<ShopContext> caller, string name, object args)
    {
        var api = (IOperationCaller)caller;
        return api.Compose<Product>(new OperationCall(api.Model.FindOperation(name, null)!, args));
    }

    private ApiCaller<ShopContext> Caller(
        Action<ApiModelBuilder> operations,
        Action<EntityBuilder<Product>>? product = null,
        Action<EntityBuilder<Category>>? category = null,
        ShopContext? shared = null)
    {
        var builder = ApiModelBuilder.For<ShopContext>()
            .Entity<Category>("Categories", c => category?.Invoke(c))
            .Entity<Product>("Products", p =>
            {
                p.BaseFilter<ITenantOwned, TenantFilter>();
                product?.Invoke(p);
            })
            .CallerContext<ShopTenant, CountingTenantContext>();
        operations(builder);
        var model = builder.Build();

        var services = new ServiceCollection();
        if (shared is null)
        {
            services.AddScoped(_ => _shop.NewContext());
        }
        else
        {
            // An instance the container does not own, as a request's context outlives one operation.
            services.AddSingleton(shared);
        }

        services.AddScoped<MutableTenant>();
        services.AddScoped<ICurrentTenant>(sp => sp.GetRequiredService<MutableTenant>());
        services.AddScoped<CountingTenantContext>();
        services.AddScoped<TenantFilter>();
        services.AddScoped<DiscontinuedInsideAllProducts>();
        services.AddScoped<DenyCheap>();
        services.AddScoped<DenyCategories>();
        services.AddScoped<CaptureDb>();
        services.AddScoped<DbHolder>();
        services.AddScoped<Cheap>();
        services.AddScoped<CheapWithCategories>();
        services.AddScoped<CountCheap>();
        services.AddScoped<Raw>();
        services.AddScoped<AllProducts>();
        services.AddScoped<Top2>();
        services.AddScoped<ByPriceDescending>();
        services.AddScoped<WithCategory>();
        services.AddScoped<WithCategoryByName>();
        services.AddScoped<Unfiltered>();
        services.AddScoped<UnfilteredByName>();
        services.AddScoped<Tracked>();
        services.AddSingleton(_recorder);
        services.AddTestModel<ShopContext>(model);
        services.AddInProcessApi<ShopContext>();
        var provider = services.BuildServiceProvider();
        _providers.Add(provider);
        return provider.GetRequiredService<IApi<ShopContext>>().For(User).With(new ShopTenant(1));
    }

    private sealed record ShopTenant(int Id);

    private sealed record PriceArgs(double MaxPrice);

    private sealed class MutableTenant : ICurrentTenant
    {
        public int Id { get; set; }
    }

    private sealed class CountingTenantContext(MutableTenant tenant) : ICallerContext<ShopTenant>
    {
        public static int Applied { get; set; }

        public ValueTask Apply(ShopTenant value, CancellationToken cancellationToken)
        {
            Applied++;
            tenant.Id = value.Id;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class DbHolder
    {
        public DbContext? Db { get; set; }
    }

    private sealed class CaptureDb(DbHolder holder) : IAuthorize<Raw>
    {
        public ValueTask<HookResult> Authorize(AuthorizeContext context)
        {
            holder.Db = context.DbContext;
            return HookResult.Continue;
        }
    }

    private sealed class Cheap(Recorder recorder) : IFunction<PriceArgs, IQueryable<Product>>
    {
        public IQueryable<Product> Invoke(PriceArgs args, FunctionContext context)
        {
            recorder.Events.Add("Cheap ran");
            return context.Query.Set<Product>().Where(p => p.Price < args.MaxPrice);
        }
    }

    private sealed class CheapWithCategories : IFunction<PriceArgs, IQueryable<Product>>
    {
        public IQueryable<Product> Invoke(PriceArgs args, FunctionContext context)
        {
            var categories = context.Query.Set<Category>().Select(c => c.Id);
            return context.Query.Set<Product>().Where(p => p.Price < args.MaxPrice && categories.Contains(p.CategoryId));
        }
    }

    private sealed class CountCheap : IFunction<PriceArgs, int>
    {
        public int Invoke(PriceArgs args, FunctionContext context) => 0;
    }

    private sealed class Raw(DbHolder holder, Recorder recorder) : IFunction<NoArgs, IQueryable<Product>>
    {
        public IQueryable<Product> Invoke(NoArgs args, FunctionContext context)
        {
            var raw = holder.Db!.Set<Product>();
            recorder.Events.Add($"raw {raw.AsNoTracking().Count()}");
            return raw;
        }
    }

    private sealed class AllProducts : IFunction<NoArgs, IQueryable<Product>>
    {
        public IQueryable<Product> Invoke(NoArgs args, FunctionContext context) => context.Query.Set<Product>();
    }

    private sealed class Top2 : IAsyncFunction<NoArgs, IQueryable<Product>>
    {
        public async ValueTask<IQueryable<Product>> InvokeAsync(NoArgs args, FunctionContext context, CancellationToken cancellationToken)
            => (await context.Query.SetAsync<Product>(cancellationToken)).OrderByDescending(p => p.Price).Take(2);
    }

    private sealed class ByPriceDescending : IFunction<NoArgs, IQueryable<Product>>
    {
        public IQueryable<Product> Invoke(NoArgs args, FunctionContext context)
            => context.Query.Set<Product>().OrderByDescending(p => p.Price);
    }

    private sealed class WithCategory : IFunction<NoArgs, IQueryable<Product>>
    {
        public IQueryable<Product> Invoke(NoArgs args, FunctionContext context)
            => context.Query.Set<Product>().Include(p => p.Category);
    }

    private sealed class WithCategoryByName : IFunction<NoArgs, IQueryable<Product>>
    {
        public IQueryable<Product> Invoke(NoArgs args, FunctionContext context)
            => context.Query.Set<Product>().Include(nameof(Product.Category));
    }

    private sealed class Unfiltered : IFunction<NoArgs, IQueryable<Product>>
    {
        public IQueryable<Product> Invoke(NoArgs args, FunctionContext context)
            => context.Query.Set<Product>().IgnoreQueryFilters().Where(p => p.Price > 0);
    }

    private sealed class UnfilteredByName : IFunction<NoArgs, IQueryable<Product>>
    {
        public IQueryable<Product> Invoke(NoArgs args, FunctionContext context)
            => context.Query.Set<Product>().IgnoreQueryFilters(["Tenant"]);
    }

    private sealed class Tracked : IFunction<NoArgs, IQueryable<Product>>
    {
        public IQueryable<Product> Invoke(NoArgs args, FunctionContext context) => context.Query.Set<Product>().AsTracking();
    }

    private sealed class DiscontinuedInsideAllProducts(Recorder recorder) : IFilter<Product>
    {
        public Expression<Func<Product, bool>> Filter(ReadContext context)
        {
            recorder.Events.Add($"discontinued {context.Invocation?.Name ?? "none"}");
            return context.Invocation?.Is<AllProducts>() == true ? p => true : p => !p.Discontinued;
        }
    }

    private sealed class DenyCheap : IAuthorize<Cheap>
    {
        public ValueTask<HookResult> Authorize(AuthorizeContext context) => HookResult.Reject(ProblemKind.Forbidden, "Not cheap");
    }

    private sealed class DenyCategories : IAuthorize<Category>
    {
        public ValueTask<HookResult> Authorize(AuthorizeContext context)
            => HookResult.Reject(ProblemKind.Forbidden, "No categories for you");
    }
}
