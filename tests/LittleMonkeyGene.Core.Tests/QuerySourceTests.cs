using System.Linq.Expressions;
using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Shop;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

public sealed class QuerySourceTests : IDisposable
{
    private const int Hammer = 1;
    private const int Saw = 2;

    private static readonly string[] HammerAndSaw = ["HAMMER", "SAW"];

    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity([new Claim("sub", "user")], "test"));

    private readonly ShopDb _shop = ShopDb.CreateSeeded();
    private readonly Recorder _recorder = new();
    private readonly List<ServiceProvider> _providers = [];
    private readonly List<ShopContext> _foreign = [];

    public QuerySourceTests()
    {
        // A view over the products that gives their names in capitals: a source that starts reads elsewhere than the
        // set without restricting rows. Double quotes name the view and its columns on every test provider.
        using var context = _shop.NewContext(logged: false);
        context.Database.ExecuteSqlRaw(
            """CREATE VIEW "ProductList" AS SELECT "Id", UPPER("Name") AS "Name", "Price", "Discontinued", "TenantId", "CategoryId" FROM "Products" """);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        foreach (var provider in _providers)
        {
            provider.Dispose();
        }

        foreach (var context in _foreign)
        {
            context.Dispose();
        }

        _shop.Dispose();
    }

    [Fact]
    public async Task Source_starts_top_level_reads_and_filters_apply_on_top()
    {
        using var shared = _shop.NewContext();
        var caller = Caller(
            p => p.Source<CapitalsView>(),
            b => b
                .Function<AllProducts, NoArgs, IQueryable<Product>>("AllProducts")
                .AsyncFunction<NamesAsync, NoArgs, string[]>("NamesAsync")
                .CollectionFunction<CollectionNames, Product, NoArgs, string[]>("CollectionNames"),
            shared);

        var list = await caller.Query<Product>().OrderBy(p => p.Name).ToListAsync(Ct);
        var count = await caller.Query<Product>().CountAsync(Ct);
        var lookup = await caller.Query<Product>().Where(p => p.Id == Saw).FirstOrDefaultAsync(Ct);
        var composed = await Compose(caller, "AllProducts").OrderBy(p => p.Name).ToListAsync(Ct);
        var set = await Invoke(caller, "NamesAsync", null);
        var collection = await Invoke(caller, "CollectionNames", typeof(Product));

        // The tenant filter applies on top of the view: tenant 2's DRILL is not read.
        list.Value.Select(p => p.Name).Should().Equal("HAMMER", "SAW");
        count.Value.Should().Be(2);
        lookup.Value!.Name.Should().Be("SAW");
        composed.Value.Select(p => p.Name).Should().Equal("HAMMER", "SAW");
        set.Value.Value.Should().BeEquivalentTo(HammerAndSaw, o => o.WithStrictOrdering());
        collection.Value.Value.Should().BeEquivalentTo(HammerAndSaw, o => o.WithStrictOrdering());
        _recorder.Events.Should().Contain("source Read [] none")
            .And.Contain("source Read [] AllProducts")
            .And.Contain("source Read [] NamesAsync")
            .And.Contain("source Read [] CollectionNames");
        shared.ChangeTracker.Entries().Should().BeEmpty();
    }

    [Fact]
    public async Task Source_is_not_used_for_writes_or_rereads()
    {
        // The source hides the Hammer from reads; a source must not restrict rows, and this shows why.
        var caller = Caller(
            p => p.Source<ExpensiveOnly>(),
            b => b
                .Function<ReturnHammer, NoArgs, Product>("ReturnHammer")
                .BoundFunction<ProductName, Product, NoArgs, string>("Name")
                .CollectionAction<CountCollection, Product, NoArgs, int>("CountCollection"));

        var read = await caller.Query<Product>().OrderBy(p => p.Name).ToListAsync(Ct);
        var update = await caller.UpdateAsync<Product>(Hammer, c => c.Set(p => p.Price, 11), cancellationToken: Ct);
        var reread = await Invoke(caller, "ReturnHammer", null);
        var located = await Invoke(caller, "Name", typeof(Product), c => c with { Key = Hammer });
        var actionOnSet = await Invoke(caller, "CountCollection", typeof(Product));
        var actionOnQuery = await Invoke(caller, "CountCollection", typeof(Product), c => c with { Collection = caller.Query<Product>() });

        read.Value.Select(p => p.Name).Should().Equal("Saw");

        // A PATCH of a row the source excludes but the set holds is located through the set, and succeeds as the
        // filters allow it.
        update.IsSuccess.Should().BeTrue();
        update.Value.Item.Price.Should().Be(11);
        (reread.Value.Value as Product)!.Name.Should().Be("Hammer");
        located.Value.Value.Should().Be("Hammer");
        actionOnSet.Value.Value.Should().Be(2);
        actionOnQuery.Value.Value.Should().Be(2);
    }

    [Fact]
    public async Task Selected_function_result_is_read_from_the_set_not_its_source()
    {
        // The source hides the cheap Hammer from reads; a result is read again from the set, selected or not.
        var caller = Caller(p => p.Source<ExpensiveOnly>(), b => b.Function<HammerList, NoArgs, IReadOnlyList<Product>>("HammerList"));
        var selection = new EntitySelection(
            SalesSelections.Create(() => new Product()),
            [SalesSelections.M((Product p) => p.Id), SalesSelections.M((Product p) => p.Name)],
            []);

        var selected = await Invoke(caller, "HammerList", null, c => c with { Selection = selection });
        var unselected = await Invoke(caller, "HammerList", null);

        selected.Value.Value.Should().BeAssignableTo<IReadOnlyList<Product>>().Which.Select(p => p.Name).Should().Equal("Hammer");
        unselected.Value.Value.Should().BeAssignableTo<IReadOnlyList<Product>>().Which.Select(p => p.Name).Should().Equal("Hammer");
    }

    [Fact]
    public async Task Source_is_not_used_through_navigations()
    {
        var caller = Caller(p => p.Source<ExpensiveOnly>());

        var reached = await caller.Query<Category>().SelectMany(c => c.Products).OrderBy(p => p.Name).ToListAsync(Ct);
        var top = await caller.Query<Product>().ToListAsync(Ct);

        reached.Value.Select(p => p.Name).Should().Equal("Hammer", "Saw");
        top.Value.Select(p => p.Name).Should().Equal("Saw");
    }

    [Fact]
    public async Task Parent_of_a_nested_path_starts_from_its_source()
    {
        // As in Categories(1)/Products(1): the parent's read is a top-level read of the categories, which starts from
        // their source, and the products are reached through the navigation, which the products' source does not start.
        // Both sources restrict rows, which a source must not do, only to show where each read starts.
        int garden;
        using (var context = _shop.NewContext(logged: false))
        {
            var category = new Category { Name = "Garden" };
            category.Products.Add(new Product { Name = "Rake", TenantId = 1, Price = 8 });
            context.Categories.Add(category);
            await context.SaveChangesAsync(Ct);
            garden = category.Id;
        }

        var caller = Caller(p => p.Source<ExpensiveOnly>(), category: c => c.Source<NotGarden>());

        var hammer = await caller.Query<Category>().Where(c => c.Name == "Tools").SelectMany(c => c.Products)
            .Where(p => p.Id == Hammer).ToListAsync(Ct);
        var rakes = await caller.Query<Category>().Where(c => c.Id == garden).SelectMany(c => c.Products).ToListAsync(Ct);

        hammer.Value.Select(p => p.Name).Should().Equal("Hammer");
        rakes.Value.Should().BeEmpty();
        _recorder.Events.Should().Contain("category source Read none").And.NotContain(e => e.StartsWith("source ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Source_with_include_is_refused()
    {
        await Refused<Including>("Include");
        await Refused<ThenIncluding>("Include");
        await Refused<Unfiltered>("IgnoreQueryFilters");

        async Task Refused<THook>(string call)
            where THook : class, IQuerySource<Product>
        {
            var read = () => Caller(p => p.Source<THook>()).Query<Product>().ToListAsync(Ct);

            await read.Should().ThrowAsync<InvalidOperationException>().WithMessage(
                $"The query source {typeof(THook).Name} of Product uses {call}; related entities are read through $expand or a projection, and the host's query filters apply to every read.");
        }
    }

    [Fact]
    public void Second_source_registration_throws()
    {
        var build = () => new ApiModelBuilder().Entity<Product>("Products", p => p.Source<ExpensiveOnly>().Source<CapitalsView>());

        build.Should().Throw<InvalidOperationException>()
            .WithMessage("Product already has the query source ExpensiveOnly; an entity has at most one.");
    }

    [Fact]
    public async Task Source_on_foreign_context_fails_loudly()
    {
        // The adapters answer an exception of a read as INTERNAL/500 and log it; its message names the source.
        var caller = Caller(p => p.Source<ForeignContextSource>(), b => b.Function<AllProducts, NoArgs, IQueryable<Product>>("AllProducts"));

        var read = () => caller.Query<Product>().ToListAsync(Ct);
        var composed = () => Compose(caller, "AllProducts").ToListAsync(Ct);

        foreach (var attempt in new[] { read, composed })
        {
            await attempt.Should().ThrowWithinAsync<InvalidOperationException>(TimeSpan.FromSeconds(30)).WithMessage(
                "The query source ForeignContextSource of Product returned a query that does not run on the operation's DbContext; start it from ReadContext.DbContext.");
        }
    }

    [Fact]
    public async Task Relaxed_filter_does_not_relax_function_results_over_a_source()
    {
        using (var context = _shop.NewContext(logged: false))
        {
            context.Products.Add(new Product { Name = "Plane", TenantId = 1, Price = 40, CategoryId = 1 });
            await context.SaveChangesAsync(Ct);
        }

        var caller = Caller(
            p => p.Source<ExpensiveOnly>().Filter<ActiveOutsideAllProducts>(),
            b => b
                .Function<AllProducts, NoArgs, IQueryable<Product>>("AllProducts")
                .Function<AllProductsList, NoArgs, List<Product>>("AllProductsList"));

        var composed = await Compose(caller, "AllProducts").OrderBy(p => p.Name).ToListAsync(Ct);
        var listed = await Invoke(caller, "AllProductsList", null);

        // Inside the function the filter relaxes, so the body reads the discontinued Saw; the result is filtered again
        // without the invocation, on top of the source, which never yields the cheap Hammer.
        composed.Value.Select(p => p.Name).Should().Equal("Plane");
        ((List<Product>)listed.Value.Value!).Select(p => p.Name).Should().Equal("Plane");
        _recorder.Events.Should().Contain("active AllProducts").And.Contain("active none").And.Contain("source Read [] AllProducts");
    }

    [Fact]
    public async Task Filters_are_collected_before_the_source_starts()
    {
        // The filter leaves a value in the operation's items; the source takes it, so each start needs its own filter run.
        var caller = Caller(
            p => p.Source<StampTaker>().Filter<Stamping>(),
            b => b
                .Function<AllProductsList, NoArgs, List<Product>>("AllProductsList")
                .AsyncFunction<NamesAsync, NoArgs, string[]>("NamesAsync")
                .CollectionFunction<CollectionNames, Product, NoArgs, string[]>("CollectionNames"));

        await caller.Query<Product>().ToListAsync(Ct);
        await Invoke(caller, "AllProductsList", null);
        await Invoke(caller, "NamesAsync", null);
        await Invoke(caller, "CollectionNames", typeof(Product));

        _recorder.Events.Where(e => e.StartsWith("source saw", StringComparison.Ordinal)).Should()
            .Equal("source saw stamp", "source saw stamp", "source saw stamp", "source saw stamp");
    }

    [Fact]
    public void Source_of_a_hidden_set_is_dropped_with_its_binding()
    {
        var model = new ApiModelBuilder()
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", p => p.Source<ExpensiveOnly>())
            .Configure(static r => ApiConfiguration.Run<HideProductsContext>(r))
            .Build();

        model.FindEntity<Product>().Should().BeNull();
        model.FindEntity<Category>().Should().NotBeNull();
    }

    private static ApiQuery<Product> Compose(ApiCaller<ShopContext> caller, string name)
    {
        var api = (IOperationCaller)caller;
        return api.Compose<Product>(new OperationCall(api.Model.FindOperation(name, null)!, NoArgs.Value));
    }

    private static Task<ApiResult<OperationOutcome>> Invoke(
        ApiCaller<ShopContext> caller,
        string name,
        Type? boundType,
        Func<OperationCall, OperationCall>? configure = null)
    {
        var api = (IOperationCaller)caller;
        var call = new OperationCall(api.Model.FindOperation(name, boundType)!, NoArgs.Value);
        return api.InvokeAsync(configure is null ? call : configure(call), Ct);
    }

    private ApiCaller<ShopContext> Caller(
        Action<EntityBuilder<Product>> product,
        Action<ApiModelBuilder>? operations = null,
        ShopContext? shared = null,
        Action<EntityBuilder<Category>>? category = null)
    {
        var builder = ApiModelBuilder.For<ShopContext>()
            .Entity<Category>("Categories", c => category?.Invoke(c))
            .Entity<Product>("Products", p =>
            {
                p.BaseFilter<ITenantOwned, TenantFilter>();
                product(p);
            })
            .Collection<Category, Product>("Products", c => c.Products)
            .CallerContext<ShopTenant, ShopTenantContext>();
        operations?.Invoke(builder);
        var model = builder.Build();

        var services = new ServiceCollection();
        if (shared is null)
        {
            services.AddScoped(_ => _shop.NewContext());
        }
        else
        {
            services.AddSingleton(shared);
        }

        services.AddScoped<MutableTenant>();
        services.AddScoped<ICurrentTenant>(sp => sp.GetRequiredService<MutableTenant>());
        services.AddScoped<ShopTenantContext>();
        services.AddScoped<TenantFilter>();
        services.AddScoped<ActiveOutsideAllProducts>();
        services.AddScoped<CapitalsView>();
        services.AddScoped<ExpensiveOnly>();
        services.AddScoped<NotGarden>();
        services.AddScoped<Including>();
        services.AddScoped<ThenIncluding>();
        services.AddScoped<Unfiltered>();
        services.AddScoped<ForeignContextSource>();
        services.AddScoped<Stamping>();
        services.AddScoped<StampTaker>();
        services.AddScoped<AllProducts>();
        services.AddScoped<AllProductsList>();
        services.AddScoped<NamesAsync>();
        services.AddScoped<CollectionNames>();
        services.AddScoped<ReturnHammer>();
        services.AddScoped<HammerList>();
        services.AddScoped<ProductName>();
        services.AddScoped<CountCollection>();
        services.AddSingleton(new ForeignContexts(() =>
        {
            var context = _shop.NewContext();
            _foreign.Add(context);
            return context;
        }));
        services.AddSingleton(_recorder);
        services.AddTestModel<ShopContext>(model);
        services.AddInProcessApi<ShopContext>();
        var provider = services.BuildServiceProvider();
        _providers.Add(provider);
        return provider.GetRequiredService<IApi<ShopContext>>().For(User).With(new ShopTenant(1));
    }

    private sealed record ShopTenant(int Id);

    private sealed class MutableTenant : ICurrentTenant
    {
        public int Id { get; set; }
    }

    private sealed class ShopTenantContext(MutableTenant tenant) : ICallerContext<ShopTenant>
    {
        public ValueTask Apply(ShopTenant value, CancellationToken cancellationToken)
        {
            tenant.Id = value.Id;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ForeignContexts(Func<ShopContext> create)
    {
        public ShopContext Create() => create();
    }

    private sealed class HideProductsContext(DbContextOptions<ShopContext> options)
        : ShopContext(options), IConfigureApi<HideProductsContext>
    {
        public static void ConfigureApi(ApiConfiguration<HideProductsContext> api) => api.Hide(db => db.Products);
    }

    private sealed class CapitalsView(Recorder recorder) : IQuerySource<Product>
    {
        public IQueryable<Product> Source(ReadContext context)
        {
            recorder.Events.Add($"source {context.Operation} [{string.Join('/', context.Path.Select(h => h.Navigation))}] {context.Invocation?.Name ?? "none"}");
            return context.DbContext.Set<Product>().FromSqlRaw("""SELECT * FROM "ProductList" """);
        }
    }

    private sealed class ExpensiveOnly(Recorder recorder) : IQuerySource<Product>
    {
        public IQueryable<Product> Source(ReadContext context)
        {
            recorder.Events.Add($"source {context.Operation} [] {context.Invocation?.Name ?? "none"}");
            return context.DbContext.Set<Product>().Where(p => p.Price > 15);
        }
    }

    private sealed class NotGarden(Recorder recorder) : IQuerySource<Category>
    {
        public IQueryable<Category> Source(ReadContext context)
        {
            recorder.Events.Add($"category source {context.Operation} {context.Invocation?.Name ?? "none"}");
            return context.DbContext.Set<Category>().Where(c => c.Name != "Garden");
        }
    }

    private sealed class Including : IQuerySource<Product>
    {
        public IQueryable<Product> Source(ReadContext context) => context.DbContext.Set<Product>().Include(p => p.Category);
    }

    private sealed class ThenIncluding : IQuerySource<Product>
    {
        public IQueryable<Product> Source(ReadContext context)
            => context.DbContext.Set<Product>().Include(p => p.Category).ThenInclude(c => c.Products).Where(p => p.Price > 0);
    }

    private sealed class Unfiltered : IQuerySource<Product>
    {
        public IQueryable<Product> Source(ReadContext context) => context.DbContext.Set<Product>().IgnoreQueryFilters().Where(p => p.Price > 0);
    }

    private sealed class ForeignContextSource(ForeignContexts contexts) : IQuerySource<Product>
    {
        public IQueryable<Product> Source(ReadContext context) => contexts.Create().Products;
    }

    private sealed class StampTaker(Recorder recorder) : IQuerySource<Product>
    {
        public IQueryable<Product> Source(ReadContext context)
        {
            recorder.Events.Add($"source saw {(context.Items.Remove("stamp", out var stamp) ? stamp : "nothing")}");
            return context.DbContext.Set<Product>();
        }
    }

    private sealed class Stamping : IFilter<Product>
    {
        public Expression<Func<Product, bool>> Filter(ReadContext context)
        {
            context.Items["stamp"] = "stamp";
            return p => true;
        }
    }

    private sealed class ActiveOutsideAllProducts(Recorder recorder) : IFilter<Product>
    {
        public Expression<Func<Product, bool>> Filter(ReadContext context)
        {
            recorder.Events.Add($"active {context.Invocation?.Name ?? "none"}");
            return context.Invocation is { Name: "AllProducts" or "AllProductsList" } ? p => true : p => !p.Discontinued;
        }
    }

    private sealed class AllProducts : IFunction<NoArgs, IQueryable<Product>>
    {
        public IQueryable<Product> Invoke(NoArgs args, FunctionContext context) => context.Query.Set<Product>();
    }

    private sealed class AllProductsList : IFunction<NoArgs, List<Product>>
    {
        public List<Product> Invoke(NoArgs args, FunctionContext context) => [.. context.Query.Set<Product>().OrderBy(p => p.Name)];
    }

    private sealed class NamesAsync : IAsyncFunction<NoArgs, string[]>
    {
        public async ValueTask<string[]> InvokeAsync(NoArgs args, FunctionContext context, CancellationToken cancellationToken)
            => await (await context.Query.SetAsync<Product>(cancellationToken)).OrderBy(p => p.Name).Select(p => p.Name).ToArrayAsync(cancellationToken);
    }

    private sealed class CollectionNames : ICollectionFunction<Product, NoArgs, string[]>
    {
        public string[] Invoke(IQueryable<Product> entities, NoArgs args, FunctionContext context)
            => [.. entities.OrderBy(p => p.Name).Select(p => p.Name)];
    }

    private sealed class ReturnHammer : IFunction<NoArgs, Product>
    {
        // Re-read by key from the set, through the filters: the source, which hides the Hammer, is not consulted.
        public Product Invoke(NoArgs args, FunctionContext context) => new() { Id = Hammer };
    }

    private sealed class HammerList : IFunction<NoArgs, IReadOnlyList<Product>>
    {
        public IReadOnlyList<Product> Invoke(NoArgs args, FunctionContext context) => [new Product { Id = Hammer }];
    }

    private sealed class ProductName : IBoundFunction<Product, NoArgs, string>
    {
        public string Invoke(Product entity, NoArgs args, FunctionContext context) => entity.Name;
    }

    private sealed class CountCollection : ICollectionAction<Product, NoArgs, int>
    {
        public async ValueTask<ApiResult<int>> InvokeAsync(
            IQueryable<Product> entities,
            NoArgs args,
            ActionContext context,
            CancellationToken cancellationToken)
            => ApiResult<int>.Success(await entities.CountAsync(cancellationToken));
    }
}
