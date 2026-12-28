using Microsoft.CodeAnalysis;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using static LittleMonkeyGene.Generators.Tests.GeneratorHarness;

namespace LittleMonkeyGene.Generators.Tests;

public sealed partial class OperationGeneratorTests
{
    private const string Context = "global::LittleMonkeyGene.ApiCaller<global::Shop.ShopContext>";

    /// <summary>
    /// One operation per interface, with argument records built by a primary constructor and by an object initializer,
    /// a nested record, collections and a record result.
    /// </summary>
    private const string Operations = """
        namespace Shop
        {
            using System.Linq;
            using System.Threading;

            public sealed record CheapArgs(double Below);
            public sealed record CancelArgs(string Reason);
            public sealed record Window(double From, double? To);
            public sealed record PriceSummary(double Min, double Max);

            public sealed class SearchArgs
            {
                public string Name { get; set; } = "";
                public int? Limit { get; init; }
                public IReadOnlyList<string> Tags { get; init; } = [];
                public int[]? Ids { get; set; }
                public Window? Price { get; set; }
                public IReadOnlyList<Window> Windows { get; set; } = [];
                public string Shout => Name.ToUpperInvariant();
            }

            public sealed class Cheap : IFunction<CheapArgs, IQueryable<Product>>
            {
                public IQueryable<Product> Invoke(CheapArgs args, FunctionContext context)
                    => context.Query.Set<Product>().Where(p => p.Price < args.Below);
            }

            public sealed class CountCheap : IAsyncFunction<CheapArgs, int>
            {
                public async ValueTask<int> InvokeAsync(CheapArgs args, FunctionContext context, CancellationToken cancellationToken)
                    => (await context.Api.Query<Product>().Where(p => p.Price < args.Below).CountAsync(cancellationToken)).Value;
            }

            public sealed class PriceOf : IBoundFunction<Product, NoArgs, double>
            {
                public double Invoke(Product entity, NoArgs args, FunctionContext context) => entity.Price;
            }

            public sealed class Siblings : IAsyncBoundFunction<Product, NoArgs, IQueryable<Product>>
            {
                public ValueTask<IQueryable<Product>> InvokeAsync(Product entity, NoArgs args, FunctionContext context, CancellationToken cancellationToken)
                    => new(context.Query.Set<Product>().Where(p => p.CategoryId == entity.CategoryId));
            }

            public sealed class Summary : ICollectionFunction<Product, NoArgs, PriceSummary>
            {
                public PriceSummary Invoke(IQueryable<Product> entities, NoArgs args, FunctionContext context)
                    => new(entities.Min(p => p.Price), entities.Max(p => p.Price));
            }

            public sealed class Search : IAsyncCollectionFunction<Product, SearchArgs, IReadOnlyList<Product>>
            {
                public ValueTask<IReadOnlyList<Product>> InvokeAsync(IQueryable<Product> entities, SearchArgs args, FunctionContext context, CancellationToken cancellationToken)
                    => new(entities.Where(p => p.Name == args.Name).ToList());
            }

            public sealed class CheapArray : IFunction<CheapArgs, Product[]>
            {
                public Product[] Invoke(CheapArgs args, FunctionContext context)
                    => context.Query.Set<Product>().Where(p => p.Price < args.Below).OrderBy(p => p.Name).ToArray();
            }

            public sealed class CheapList : IFunction<CheapArgs, List<Product>>
            {
                public List<Product> Invoke(CheapArgs args, FunctionContext context)
                    => context.Query.Set<Product>().Where(p => p.Price < args.Below).OrderBy(p => p.Name).ToList();
            }

            public sealed class Restock : IAction<CheapArgs, NoResult>
            {
                public ValueTask<ApiResult<NoResult>> InvokeAsync(CheapArgs args, ActionContext context, CancellationToken cancellationToken)
                    => new(NoResult.Value);
            }

            public sealed class Discontinue : IBoundAction<Product, NoArgs, Product>
            {
                public ValueTask<ApiResult<Product>> InvokeAsync(Product entity, NoArgs args, ActionContext context, CancellationToken cancellationToken)
                {
                    entity.Discontinued = true;
                    return new(entity);
                }
            }

            [OperationName("Withdraw")]
            public sealed class DiscontinueAll : ICollectionAction<Product, CancelArgs, int>
            {
                public ValueTask<ApiResult<int>> InvokeAsync(IQueryable<Product> entities, CancelArgs args, ActionContext context, CancellationToken cancellationToken)
                    => new(entities.Count());
            }

            public sealed class DiscontinueAuthorizer : IAuthorize<Discontinue>
            {
                public ValueTask<HookResult> Authorize(AuthorizeContext context) => new(HookResult.Continue);
            }
        }

        """;

    /// <summary>
    /// Builds a service provider over the Shop in the database the test configures and calls the generated typed methods the way an
    /// application does; the test reaches it through one reflection call.
    /// </summary>
    private const string Runtime = """
        namespace Shop
        {
            using System.Linq;
            using System.Threading;
            using Microsoft.Extensions.DependencyInjection;

            public sealed class CurrentTenant : ICurrentTenant
            {
                public int Id => 1;
            }

            public static class Runtime
            {
                public static async Task<string> RunAsync(Action<DbContextOptionsBuilder> database, CancellationToken cancellationToken)
                {
                    var services = new ServiceCollection();
                    services.AddDbContext<ShopContext>(database);
                    services.AddScoped<ICurrentTenant, CurrentTenant>();
                    services.AddShopContextApi();
                    using var provider = services.BuildServiceProvider();
                    using (var scope = provider.CreateScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<ShopContext>();
                        db.Database.EnsureCreated();
                        var tools = new Category { Id = 1, Name = "Tools" };
                        db.Add(tools);
                        db.Add(new Product { Id = 1, Name = "Hammer", Price = 5, TenantId = 1, Category = tools });
                        db.Add(new Product { Id = 2, Name = "Saw", Price = 8, TenantId = 1, Category = tools });
                        db.Add(new Product { Id = 3, Name = "Drill", Price = 90, TenantId = 1, Category = tools });
                        db.SaveChanges();
                    }

                    var caller = provider.GetRequiredService<IApi<ShopContext>>().For(new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity("test")));
                    var count = await caller.CountCheapAsync(new CheapArgs(10), cancellationToken);
                    var cheap = await caller.Cheap(new CheapArgs(10)).OrderBy(p => p.Name).ToListAsync(cancellationToken);
                    var price = await caller.PriceOfProductAsync(3, cancellationToken);
                    var summary = await caller.SummaryProductsAsync(caller.Query<Product>().Where(p => p.Price < 10), cancellationToken);
                    var discontinued = await caller.DiscontinueProductAsync(1, cancellationToken);
                    var after = await caller.Cheap(new CheapArgs(10)).ToListAsync(cancellationToken);
                    var withdrawn = await caller.WithdrawProductsAsync(new CancelArgs("old"), cancellationToken: cancellationToken);
                    var missing = await caller.PriceOfProductAsync(42, cancellationToken);
                    var array = await caller.CheapArrayAsync(new CheapArgs(100), cancellationToken);
                    var emptyArray = await caller.CheapArrayAsync(new CheapArgs(1), cancellationToken);
                    var list = await caller.CheapListAsync(new CheapArgs(100), cancellationToken);
                    var search = await caller.SearchProductsAsync(new SearchArgs { Name = "Drill", Windows = [new Window(1, null)] }, cancellationToken: cancellationToken);
                    var siblings = await caller.SiblingsProduct(2).OrderBy(p => p.Name).ToListAsync(cancellationToken);
                    var restocked = await caller.RestockAsync(new CheapArgs(1), cancellationToken);
                    return string.Join(
                        " | ",
                        count.Value,
                        string.Join(",", cheap.Value.Select(p => p.Name)),
                        price.Value,
                        summary.Value,
                        discontinued.IsSuccess + ":" + (discontinued.Value is null),
                        string.Join(",", after.Value.Select(p => p.Name)),
                        withdrawn.Value,
                        missing.Problem?.Kind,
                        array.Value.GetType().Name + ":" + string.Join(",", array.Value.Select(p => p.Name)),
                        emptyArray.Value.GetType().Name + ":" + emptyArray.Value.Length,
                        list.Value.GetType().Name + ":" + string.Join(",", list.Value.Select(p => p.Name)),
                        string.Join(",", search.Value.Select(p => p.Name)),
                        string.Join(",", siblings.Value.Select(p => p.Name)),
                        restocked.Value == NoResult.Value);
                }
            }
        }

        """;

    [Fact]
    public void Operations_are_registered_with_their_interface_and_name()
    {
        var run = Run(Model, Operations);

        run.Problems.Should().BeEmpty();
        var text = run.Single;
        text.Should().Contain("builder.BoundAction<global::Shop.Discontinue, global::Shop.Product, global::LittleMonkeyGene.NoArgs, global::Shop.Product>(\"Discontinue\"");
        text.Should().Contain("TryAddScoped<global::Shop.Discontinue>(services)");
        text.Should().Contain("builder.Function<global::Shop.Cheap, global::Shop.CheapArgs, global::System.Linq.IQueryable<global::Shop.Product>>(\"Cheap\", static op => op.ResultCheckedAtCompileTime());");
        text.Should().Contain("builder.AsyncFunction<global::Shop.CountCheap, global::Shop.CheapArgs, int>(\"CountCheap\"");
        text.Should().Contain("builder.BoundFunction<global::Shop.PriceOf, global::Shop.Product, global::LittleMonkeyGene.NoArgs, double>(\"PriceOf\"");
        text.Should().Contain("builder.AsyncBoundFunction<global::Shop.Siblings, global::Shop.Product, global::LittleMonkeyGene.NoArgs, global::System.Linq.IQueryable<global::Shop.Product>>(\"Siblings\"");
        text.Should().Contain("builder.CollectionFunction<global::Shop.Summary, global::Shop.Product, global::LittleMonkeyGene.NoArgs, global::Shop.PriceSummary>(\"Summary\"");
        text.Should().Contain("builder.AsyncCollectionFunction<global::Shop.Search, global::Shop.Product, global::Shop.SearchArgs, global::System.Collections.Generic.IReadOnlyList<global::Shop.Product>>(\"Search\"");
        text.Should().Contain("builder.Action<global::Shop.Restock, global::Shop.CheapArgs, global::LittleMonkeyGene.NoResult>(\"Restock\"");
        text.Should().Contain("builder.CollectionAction<global::Shop.DiscontinueAll, global::Shop.Product, global::Shop.CancelArgs, int>(\"Withdraw\"");
    }

    [Fact]
    public void Result_is_marked_checked_only_when_the_types_pass_the_compile_time_check()
    {
        const string Source = """
            #pragma warning disable LMG023
            namespace Shop
            {
                public sealed record Holder(int Count, Product Product);
                public sealed record Outer(string Name, Holder Holder);
                public sealed class Leaky : IFunction<NoArgs, Outer> { public Outer Invoke(NoArgs args, FunctionContext context) => null!; }
                public sealed class Clean : IFunction<NoArgs, int> { public int Invoke(NoArgs args, FunctionContext context) => 0; }
            }
            """;

        var text = Run(Model, Source).Single;

        text.Should().Contain("builder.Function<global::Shop.Leaky, global::LittleMonkeyGene.NoArgs, global::Shop.Outer>(\"Leaky\");");
        text.Should().Contain("builder.Function<global::Shop.Clean, global::LittleMonkeyGene.NoArgs, int>(\"Clean\", static op => op.ResultCheckedAtCompileTime());");
    }

    [Fact]
    public void Result_with_a_public_field_is_not_marked_checked()
    {
        const string Source = """
            namespace Shop
            {
                public sealed class Inner { public Product P = null!; }
                public sealed record Summary(Inner Inner);
                public sealed class Scalar { public int Count; }
                public sealed class Leaky : IFunction<NoArgs, Summary> { public Summary Invoke(NoArgs args, FunctionContext context) => null!; }
                public sealed class Fielded : IFunction<NoArgs, Scalar> { public Scalar Invoke(NoArgs args, FunctionContext context) => null!; }
            }
            """;

        var text = Run(Model, Source).Single;

        text.Should().Contain("builder.Function<global::Shop.Leaky, global::LittleMonkeyGene.NoArgs, global::Shop.Summary>(\"Leaky\");");
        text.Should().Contain("builder.Function<global::Shop.Fielded, global::LittleMonkeyGene.NoArgs, global::Shop.Scalar>(\"Fielded\");");
    }

    [Fact]
    public void OperationName_attribute_overrides_the_name()
    {
        var text = Run(Model, Operations).Single;

        text.Should().Contain("(\"Withdraw\", static op => op.ResultCheckedAtCompileTime());");
        text.Should().NotContain("\"DiscontinueAll\"");
        text.Should().Contain("new global::LittleMonkeyGene.OperationEntry<global::Shop.CancelArgs>(\n                    \"Withdraw\",");
        text.Should().Contain(" WithdrawProductsAsync(this ");
    }

    [Fact]
    public void Operation_authorizer_is_registered_on_the_operation()
    {
        var text = Run(Model, Operations).Single;

        text.Should().Contain("(\"Discontinue\", static op => op.ResultCheckedAtCompileTime().Authorize<global::Shop.DiscontinueAuthorizer>());");
        text.Should().Contain("TryAddScoped<global::Shop.DiscontinueAuthorizer>(services)");
        EntityBlockOrEmpty(text, "Products").Should().NotContain("DiscontinueAuthorizer");
        EntityBlockOrEmpty(text, "Categories").Should().NotContain("DiscontinueAuthorizer");
    }

    [Fact]
    public void Result_nullability_follows_the_annotation()
    {
        const string results = """
            namespace Shop
            {
                public sealed record Stats(int Count);

                public sealed class MaybeName : IFunction<NoArgs, string?>
                {
                    public string? Invoke(NoArgs args, FunctionContext context) => null;
                }

                public sealed class Name : IFunction<NoArgs, string>
                {
                    public string Invoke(NoArgs args, FunctionContext context) => "";
                }

                public sealed class MaybeCount : IFunction<NoArgs, int?>
                {
                    public int? Invoke(NoArgs args, FunctionContext context) => null;
                }

                public sealed class Totals : IFunction<NoArgs, Stats>
                {
                    public Stats Invoke(NoArgs args, FunctionContext context) => new(0);
                }

                public sealed class MaybeTotals : IAsyncFunction<NoArgs, Stats?>
                {
                    public ValueTask<Stats?> InvokeAsync(NoArgs args, FunctionContext context, System.Threading.CancellationToken cancellationToken) => new((Stats?)null);
                }
            }

            """;

        var text = Run(Model, results).Single;

        bool? ResultIsNullable(string name)
        {
            var match = System.Text.RegularExpressions.Regex.Match(
                text,
                "OperationEntry<[^>]+>\\(\\n\\s+\"" + name + "\",\\n.*?\\n\\s+(true|false),\\n\\s+[^\\n]*?static v =>",
                System.Text.RegularExpressions.RegexOptions.Singleline);
            return match.Success ? match.Groups[1].Value == "true" : null;
        }

        ResultIsNullable("MaybeName").Should().BeTrue();
        ResultIsNullable("Name").Should().BeFalse();
        ResultIsNullable("MaybeCount").Should().BeTrue();
        ResultIsNullable("Totals").Should().BeFalse();
        ResultIsNullable("MaybeTotals").Should().BeTrue();
    }

    [Fact]
    public void Args_factory_uses_the_primary_constructor()
    {
        var text = Run(Model, Operations).Single;

        text.Should().Contain("global::LittleMonkeyGene.OperationArgumentException.Guard<global::Shop.CancelArgs>(static v => new global::Shop.CancelArgs((string)v[\"Reason\"]!))");
        text.Should().Contain("new global::LittleMonkeyGene.ParameterEntry(\"Reason\", typeof(string), false, false, null)");
        text.Should().Contain("static v => global::LittleMonkeyGene.NoArgs.Value");
    }

    [Fact]
    public void Record_factories_convert_the_records_argument_exceptions_and_still_compile()
    {
        // The guard wraps the whole construction, initializer included; NoArgs has no record to guard.
        var run = Run(Model, Operations);

        run.Problems.Should().BeEmpty();
        var text = run.Single;
        text.Should().Contain("global::LittleMonkeyGene.OperationArgumentException.Guard<global::Shop.CancelArgs>(static v => new global::Shop.CancelArgs(");
        text.Should().Contain("global::LittleMonkeyGene.OperationArgumentException.Guard<global::Shop.SearchArgs>(static v => new global::Shop.SearchArgs { ");
        text.Should().Contain("new global::LittleMonkeyGene.RecordEntry<global::Shop.Window>([");
        text.Should().Contain("global::LittleMonkeyGene.OperationArgumentException.Guard<global::Shop.Window>(static v => new global::Shop.Window(");
        text.Should().NotContain("Guard<global::LittleMonkeyGene.NoArgs>");
        UnguardedRecordFactory().Matches(text).Should().BeEmpty();
    }

    [Fact]
    public void Args_factory_uses_an_object_initializer_with_nested_records_and_collections()
    {
        var text = Run(Model, Operations).Single;

        text.Should().Contain("global::LittleMonkeyGene.OperationArgumentException.Guard<global::Shop.SearchArgs>(static v => new global::Shop.SearchArgs { Name = (string)v[\"Name\"]!, Limit = (v.TryGetValue(\"Limit\", out var value1) ? (int?)value1 : null)");
        text.Should().Contain("Tags = [.. global::System.Linq.Enumerable.Cast<string>((global::System.Collections.IEnumerable)v[\"Tags\"]!)]");
        text.Should().Contain("Price = (v.TryGetValue(\"Price\", out var value4) ? (global::Shop.Window?)value4 : null)");
        text.Should().NotContain("Shout =");
        text.Should().Contain("new global::LittleMonkeyGene.ParameterEntry(\"Limit\", typeof(int), true, false, null)");
        text.Should().Contain("new global::LittleMonkeyGene.ParameterEntry(\"Ids\", typeof(int), true, true, null)");
        text.Should().Contain("new global::LittleMonkeyGene.ParameterEntry(\"Price\", typeof(global::Shop.Window), true, false, typeof(global::Shop.Window))");
        text.Should().Contain("new global::LittleMonkeyGene.ParameterEntry(\"Windows\", typeof(global::Shop.Window), false, true, typeof(global::Shop.Window))");
        text.Should().Contain("new global::LittleMonkeyGene.RecordEntry<global::Shop.Window>(");
        text.Should().Contain("new global::LittleMonkeyGene.RecordMember<global::Shop.Window>(\"To\", typeof(double), true, false, null, static r => r.To)");
        text.Should().Contain("global::LittleMonkeyGene.OperationArgumentException.Guard<global::Shop.Window>(static v => new global::Shop.Window((double)v[\"From\"]!, (v.TryGetValue(\"To\", out var value1) ? (double?)value1 : null)))");
    }

    [Fact]
    public void Result_record_is_described_without_a_factory_and_entities_are_not_records()
    {
        var text = Run(Model, Operations).Single;

        text.Should().Contain("new global::LittleMonkeyGene.RecordEntry<global::Shop.PriceSummary>(");
        text.Should().Contain("new global::LittleMonkeyGene.RecordMember<global::Shop.PriceSummary>(\"Min\", typeof(double), false, false, null, static r => r.Min)");
        text.Should().NotContain("RecordEntry<global::Shop.Product>");
        text.Should().NotContain("RecordEntry<global::Shop.Category>");
    }

    [Fact]
    public void Typed_methods_are_emitted()
    {
        var text = Run(Model, Operations).Single;

        text.Should().Contain($"public static global::System.Threading.Tasks.Task<global::LittleMonkeyGene.ApiResult<global::Shop.Product?>> DiscontinueProductAsync(this {Context} caller, object key, global::System.Threading.CancellationToken cancellationToken = default)");
        text.Should().Contain($"public static global::LittleMonkeyGene.ApiQuery<global::Shop.Product> Cheap(this {Context} caller, global::Shop.CheapArgs args)");
        text.Should().Contain($"public static global::LittleMonkeyGene.ApiQuery<global::Shop.Product> SiblingsProduct(this {Context} caller, object key)");
        text.Should().Contain($"CountCheapAsync(this {Context} caller, global::Shop.CheapArgs args, global::System.Threading.CancellationToken cancellationToken = default)");
        text.Should().Contain($"SummaryProductsAsync(this {Context} caller, global::LittleMonkeyGene.ApiQuery<global::Shop.Product>? entities = null, global::System.Threading.CancellationToken cancellationToken = default)");
        text.Should().Contain($"WithdrawProductsAsync(this {Context} caller, global::Shop.CancelArgs args, global::LittleMonkeyGene.ApiQuery<global::Shop.Product>? entities = null, global::System.Threading.CancellationToken cancellationToken = default)");
        text.Should().NotContain(" CheapAsync(");
        text.Should().NotContain(" SiblingsProductAsync(");
    }

    [Fact]
    public async Task Output_compiles_and_runs()
    {
        var run = RunDiagnosingDocumentation(Model, Operations, Runtime);
        run.Problems.Should().BeEmpty();
        var assembly = Load(run);
        var runAsync = assembly.GetType("Shop.Runtime", throwOnError: true)!.GetMethod("RunAsync")!;
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var database = new Action<DbContextOptionsBuilder>(options => options.UseSqlite(connection));

        var result = await (Task<string>)runAsync.Invoke(null, [database, TestContext.Current.CancellationToken])!;

        result.Should().Be("2 | Hammer,Saw | 90 | PriceSummary { Min = 5, Max = 8 } | True:True | Saw | 2 | NotFound | Product[]:Drill,Saw | Product[]:0 | List`1:Drill,Saw | Drill | Drill,Saw | True");
    }

    [Fact]
    public void Operation_that_is_also_a_hook_is_registered_once()
    {
        var run = Run(Model, """
            namespace Shop
            {
                using System.Linq;

                public sealed class Visible : IFunction<NoArgs, IQueryable<Product>>, IFilter<Product>
                {
                    public IQueryable<Product> Invoke(NoArgs args, FunctionContext context) => context.Query.Set<Product>();
                    public Expression<Func<Product, bool>> Filter(ReadContext context) => p => p.Price > 0;
                }
            }
            """);

        run.Problems.Should().BeEmpty();
        var text = run.Single;
        text.IndexOf("TryAddScoped<global::Shop.Visible>", StringComparison.Ordinal)
            .Should().BePositive().And.Be(text.LastIndexOf("TryAddScoped<global::Shop.Visible>", StringComparison.Ordinal));
        EntityBlock(text, "Products").Should().Contain(".Filter<global::Shop.Visible>()");
        text.Should().Contain("builder.Function<global::Shop.Visible, global::LittleMonkeyGene.NoArgs, global::System.Linq.IQueryable<global::Shop.Product>>(\"Visible\"");
    }

    [Fact]
    public void Classes_the_generator_cannot_wire_are_not_operations()
    {
        var run = Run(Model, """
            namespace Shop
            {
                using System.Linq;

                public abstract class Abstract : IFunction<NoArgs, int> { public int Invoke(NoArgs args, FunctionContext context) => 1; }
                public sealed class Open<T> : IFunction<NoArgs, int> { public int Invoke(NoArgs args, FunctionContext context) => 1; }
                public sealed class Two : IFunction<NoArgs, int>, IAsyncFunction<NoArgs, int>
                {
                    public int Invoke(NoArgs args, FunctionContext context) => 1;
                    public ValueTask<int> InvokeAsync(NoArgs args, FunctionContext context, System.Threading.CancellationToken cancellationToken) => new(1);
                }
                public static class Outer
                {
                    private sealed class Hidden : IFunction<NoArgs, int> { public int Invoke(NoArgs args, FunctionContext context) => 1; }
                }
            }
            """);

        run.Problems.Should().BeEmpty();
        run.Single.Should().NotContainAny("Abstract", "Open", "Two", "Hidden");
    }

    [Fact]
    public void Internal_operation_gets_internal_typed_methods()
    {
        var run = Run(Model, """
            namespace Shop
            {
                internal sealed class Secret : IFunction<NoArgs, int> { public int Invoke(NoArgs args, FunctionContext context) => 1; }
            }
            """);

        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain($"internal static global::System.Threading.Tasks.Task<global::LittleMonkeyGene.ApiResult<int>> SecretAsync(this {Context} caller, global::System.Threading.CancellationToken cancellationToken = default)");
    }

    [Fact]
    public void Operations_go_to_the_context_whose_entities_they_name()
    {
        var run = Run(Model, Zoo, """
            namespace Shop
            {
                public sealed class Discontinue : IBoundAction<Product, NoArgs, NoResult>
                {
                    public ValueTask<ApiResult<NoResult>> InvokeAsync(Product entity, NoArgs args, ActionContext context, System.Threading.CancellationToken cancellationToken) => new(NoResult.Value);
                }

                public sealed class Ping : IFunction<NoArgs, int> { public int Invoke(NoArgs args, FunctionContext context) => 1; }
            }

            namespace Zoo
            {
                public sealed class Feed : IBoundAction<Animal, NoArgs, NoResult>
                {
                    public ValueTask<ApiResult<NoResult>> InvokeAsync(Animal entity, NoArgs args, ActionContext context, System.Threading.CancellationToken cancellationToken) => new(NoResult.Value);
                }

                public sealed class Oldest : IFunction<NoArgs, Dog?> { public Dog? Invoke(NoArgs args, FunctionContext context) => null; }

                public sealed class Mixed : IBoundFunction<Shop.Product, NoArgs, Dog?> { public Dog? Invoke(Shop.Product entity, NoArgs args, FunctionContext context) => null; }
            }
            """);

        run.Problems.Should().BeEmpty();
        run.Generated.Should().HaveCount(2);
        var shop = run.Generated.Single(g => g.Contains("class ShopContextApi", StringComparison.Ordinal));
        var zoo = run.Generated.Single(g => g.Contains("class ZooContextApi", StringComparison.Ordinal));
        shop.Should().Contain("builder.BoundAction<global::Shop.Discontinue,").And.Contain("builder.Function<global::Shop.Ping,");
        shop.Should().NotContainAny("Feed", "Oldest", "Mixed");
        zoo.Should().Contain("builder.BoundAction<global::Zoo.Feed,").And.Contain("builder.Function<global::Zoo.Oldest,").And.Contain("builder.Function<global::Shop.Ping,");
        zoo.Should().NotContainAny("Discontinue", "Mixed");
    }

    [Fact]
    public void An_operation_authorizer_for_one_context_authorizes_it_there_only()
    {
        var run = Run(SharedSupplier, """
            public sealed class SupplierAverage : IFunction<NoArgs, int> { public int Invoke(NoArgs args, FunctionContext context) => 1; }

            public sealed class SupplierAverageAuthorizer : IAuthorize<SupplierAverage>, IForContext<ShopContext>
            {
                public ValueTask<HookResult> Authorize(AuthorizeContext context) => new(HookResult.Continue);
            }
            """);

        run.Problems.Should().BeEmpty();
        var shop = run.Generated.Single(g => g.Contains("class ShopContextApi", StringComparison.Ordinal));
        var zoo = run.Generated.Single(g => g.Contains("class ZooContextApi", StringComparison.Ordinal));
        shop.Should().Contain("builder.Function<global::SupplierAverage, global::LittleMonkeyGene.NoArgs, int>(\"SupplierAverage\", static op => op.ResultCheckedAtCompileTime().Authorize<global::SupplierAverageAuthorizer>());")
            .And.Contain("TryAddScoped<global::SupplierAverageAuthorizer>(services);");
        zoo.Should().Contain("builder.Function<global::SupplierAverage, global::LittleMonkeyGene.NoArgs, int>(\"SupplierAverage\", static op => op.ResultCheckedAtCompileTime());")
            .And.NotContain("SupplierAverageAuthorizer");
    }

    // Operations per context
    [Fact]
    public void An_operation_without_entity_types_goes_to_every_context()
    {
        var run = Run(SharedSupplier, "public sealed class Ping : IFunction<NoArgs, int> { public int Invoke(NoArgs args, FunctionContext context) => 1; }");

        run.Problems.Should().BeEmpty();
        var (shop, zoo) = ShopAndZoo(run);
        shop.Should().Contain("builder.Function<global::Ping, global::LittleMonkeyGene.NoArgs, int>(\"Ping\"")
            .And.Contain("PingAsync(this global::LittleMonkeyGene.ApiCaller<global::ShopContext> caller");
        zoo.Should().Contain("builder.Function<global::Ping, global::LittleMonkeyGene.NoArgs, int>(\"Ping\"")
            .And.Contain("PingAsync(this global::LittleMonkeyGene.ApiCaller<global::ZooContext> caller");
    }

    [Fact]
    public void An_operation_limited_to_one_context_goes_there_only()
    {
        var run = Run(SharedSupplier, "public sealed class PriceCount : IFunction<NoArgs, int>, IForContext<ShopContext> { public int Invoke(NoArgs args, FunctionContext context) => 1; }");

        run.Problems.Should().BeEmpty();
        var (shop, zoo) = ShopAndZoo(run);
        shop.Should().Contain("builder.Function<global::PriceCount, global::LittleMonkeyGene.NoArgs, int>(\"PriceCount\"")
            .And.Contain("PriceCountAsync(this global::LittleMonkeyGene.ApiCaller<global::ShopContext> caller");
        zoo.Should().NotContain("PriceCount");
    }

    [Fact]
    public void An_operation_over_a_shared_type_goes_to_both()
    {
        var run = Run(SharedSupplier, "public sealed class Score : IBoundFunction<Supplier, NoArgs, int> { public int Invoke(Supplier entity, NoArgs args, FunctionContext context) => 1; }");

        run.Problems.Should().BeEmpty();
        var (shop, zoo) = ShopAndZoo(run);
        shop.Should().Contain("builder.BoundFunction<global::Score, global::Supplier, global::LittleMonkeyGene.NoArgs, int>(\"Score\"")
            .And.Contain("ScoreSupplierAsync(this global::LittleMonkeyGene.ApiCaller<global::ShopContext> caller");
        zoo.Should().Contain("builder.BoundFunction<global::Score, global::Supplier, global::LittleMonkeyGene.NoArgs, int>(\"Score\"")
            .And.Contain("ScoreSupplierAsync(this global::LittleMonkeyGene.ApiCaller<global::ZooContext> caller");
    }

    [Theory]
    [InlineData("")]
    [InlineData(", IForContext<ShopContext>")]
    public void An_operation_spanning_two_contexts_goes_to_neither(string marker)
    {
        var run = Run(SharedSupplier, "public sealed class ProductAnimals : IBoundFunction<Product, NoArgs, Animal?>" + marker + " { public Animal? Invoke(Product entity, NoArgs args, FunctionContext context) => null; }");

        run.Problems.Should().BeEmpty();
        var (shop, zoo) = ShopAndZoo(run);
        shop.Should().NotContain("ProductAnimals");
        zoo.Should().NotContain("ProductAnimals");
    }

    [Fact]
    public void An_operation_limited_to_a_context_whose_types_it_does_not_name_goes_to_neither()
    {
        var run = Run(SharedSupplier, "public sealed class AnimalCount : IBoundFunction<Animal, NoArgs, int>, IForContext<ShopContext> { public int Invoke(Animal entity, NoArgs args, FunctionContext context) => 1; }");

        run.Problems.Should().BeEmpty();
        var (shop, zoo) = ShopAndZoo(run);
        shop.Should().NotContain("AnimalCount");
        zoo.Should().NotContain("AnimalCount");
    }

    [Fact]
    public void Same_named_operations_on_different_bindings_get_distinct_methods()
    {
        var run = Run(Model, """
            namespace Shop
            {
                using System.Linq;
                using System.Threading;

                [OperationName("Archive")]
                public sealed class ArchiveProduct : IBoundAction<Product, NoArgs, NoResult>
                {
                    public ValueTask<ApiResult<NoResult>> InvokeAsync(Product entity, NoArgs args, ActionContext context, CancellationToken cancellationToken) => new(NoResult.Value);
                }

                [OperationName("Archive")]
                public sealed class ArchiveCategory : IBoundAction<Category, NoArgs, NoResult>
                {
                    public ValueTask<ApiResult<NoResult>> InvokeAsync(Category entity, NoArgs args, ActionContext context, CancellationToken cancellationToken) => new(NoResult.Value);
                }

                [OperationName("Archive")]
                public sealed class ArchiveAll : IAction<NoArgs, NoResult>
                {
                    public ValueTask<ApiResult<NoResult>> InvokeAsync(NoArgs args, ActionContext context, CancellationToken cancellationToken) => new(NoResult.Value);
                }

                [OperationName("Archive")]
                public sealed class ArchiveCategories : ICollectionAction<Category, NoArgs, NoResult>
                {
                    public ValueTask<ApiResult<NoResult>> InvokeAsync(IQueryable<Category> entities, NoArgs args, ActionContext context, CancellationToken cancellationToken) => new(NoResult.Value);
                }

                [OperationName("ArchiveOldProducts")]
                public sealed class ArchiveOld : ICollectionAction<Product, NoArgs, NoResult>
                {
                    public ValueTask<ApiResult<NoResult>> InvokeAsync(IQueryable<Product> entities, NoArgs args, ActionContext context, CancellationToken cancellationToken) => new(NoResult.Value);
                }

                [OperationName("class")]
                public sealed class Keyword : IFunction<NoArgs, IQueryable<Product>>
                {
                    public IQueryable<Product> Invoke(NoArgs args, FunctionContext context) => context.Query.Set<Product>();
                }
            }
            """);

        run.Problems.Should().BeEmpty();
        var text = run.Single;
        text.Should().Contain($" ArchiveProductAsync(this {Context} caller, object key,");
        text.Should().Contain($" ArchiveCategoryAsync(this {Context} caller, object key,");
        text.Should().Contain($" ArchiveAsync(this {Context} caller, global::System.Threading.CancellationToken");
        text.Should().Contain($" ArchiveCategoriesAsync(this {Context} caller, global::LittleMonkeyGene.ApiQuery<global::Shop.Category>? entities");
        text.Should().Contain($" ArchiveOldProductsAsync(this {Context} caller, global::LittleMonkeyGene.ApiQuery<global::Shop.Product>? entities");
        text.Should().Contain($" @class(this {Context} caller)");
    }

    [Fact]
    public void Properties_that_differ_only_by_case_are_read()
    {
        var run = Run(
            Model.Replace("public List<Product> Products", "public string NAME => Name; public List<Product> Products", StringComparison.Ordinal),
            """
            namespace Shop
            {
                public sealed record Pair(int a) { public int A => a; }
                public sealed class Both { public Both(int value) { Value = value; } public int Value { get; } public int VALUE => Value; }
                public sealed class First : IFunction<Pair, Category?> { public Category? Invoke(Pair args, FunctionContext context) => null; }
                public sealed class Second : IFunction<NoArgs, Both> { public Both Invoke(NoArgs args, FunctionContext context) => new(1); }
            }
            """);

        run.Problems.Should().BeEmpty();
        var text = run.Single;
        text.Should().Contain("global::LittleMonkeyGene.OperationArgumentException.Guard<global::Shop.Pair>(static v => new global::Shop.Pair((int)v[\"a\"]!))");
        text.Should().Contain("new global::LittleMonkeyGene.RecordMember<global::Shop.Both>(\"VALUE\"");
        text.Should().Contain("builder.Function<global::Shop.First,");
        TableEntityBlock(text, "Categories").Should().Contain("(\"NAME\"");
    }

    [Fact]
    public void Result_only_record_describes_computed_properties()
    {
        var run = Run(Model, """
            namespace Shop
            {
                public sealed record Totals(decimal Net, decimal Vat) { public decimal Gross => Net + Vat; }
                public sealed class Report : IFunction<NoArgs, Totals> { public Totals Invoke(NoArgs args, FunctionContext context) => new(1, 2); }
            }
            """);

        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("new global::LittleMonkeyGene.RecordEntry<global::Shop.Totals>([")
            .And.Contain("RecordMember<global::Shop.Totals>(\"Net\"")
            .And.Contain("RecordMember<global::Shop.Totals>(\"Vat\"")
            .And.Contain("RecordMember<global::Shop.Totals>(\"Gross\", typeof(decimal), false, false, null, static r => r.Gross)], null)");
    }

    [Fact]
    public void Nested_and_global_namespace_operations_compile()
    {
        var run = Run(Model, """
            public sealed class GlobalOp : IFunction<NoArgs, int> { public int Invoke(NoArgs args, FunctionContext context) => 1; }

            namespace Shop
            {
                public static class Ops
                {
                    public sealed class Nested : IFunction<NoArgs, int> { public int Invoke(NoArgs args, FunctionContext context) => 1; }
                }
            }
            """);

        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain($" GlobalOpAsync(this {Context} caller,")
            .And.Contain("typeof(global::GlobalOp)")
            .And.Contain($" NestedAsync(this {Context} caller,")
            .And.Contain("builder.Function<global::Shop.Ops.Nested,");
    }

    [Fact]
    public void Colliding_typed_methods_are_both_left_out_and_the_operations_stay_registered()
    {
        var run = Run(Model, """
            namespace Shop
            {
                public sealed class ArchiveProducts : IAction<NoArgs, int> { public ValueTask<ApiResult<int>> InvokeAsync(NoArgs args, ActionContext context, System.Threading.CancellationToken cancellationToken) => default; }
                public sealed class Archive : ICollectionAction<Product, NoArgs, int> { public ValueTask<ApiResult<int>> InvokeAsync(System.Linq.IQueryable<Product> entities, NoArgs args, ActionContext context, System.Threading.CancellationToken cancellationToken) => default; }
                public sealed class Keep : IAction<NoArgs, int> { public ValueTask<ApiResult<int>> InvokeAsync(NoArgs args, ActionContext context, System.Threading.CancellationToken cancellationToken) => default; }
            }
            """);

        run.Problems.Should().BeEmpty();
        run.Single.Should().NotContain(" ArchiveProductsAsync(")
            .And.Contain("builder.Action<global::Shop.ArchiveProducts,")
            .And.Contain("builder.CollectionAction<global::Shop.Archive,")
            .And.Contain($" KeepAsync(this {Context} caller,");
    }

    [Fact]
    public void Editing_an_operation_body_keeps_the_table_step_cached()
    {
        var first = Run(Model, Operations);

        var (_, reasons) = Rerun(first, 1, text => text.Replace("p => p.Price < args.Below);", "p => p.Price <= args.Below);", StringComparison.Ordinal));

        reasons.Should().NotBeEmpty();
        reasons.Should().OnlyContain(
            reason => reason == IncrementalStepRunReason.Cached || reason == IncrementalStepRunReason.Unchanged,
            "an edit to an operation body does not change the operation table");
    }

    [Fact]
    public void Editing_an_operation_signature_reruns_emission()
    {
        var first = Run(Model, Operations);

        var (generated, _) = Rerun(first, 1, text => text.Replace("IAction<CheapArgs, NoResult>", "IAction<CancelArgs, NoResult>", StringComparison.Ordinal)
            .Replace("InvokeAsync(CheapArgs args, ActionContext", "InvokeAsync(CancelArgs args, ActionContext", StringComparison.Ordinal));

        generated.Should().ContainSingle().Which.Should().Contain("builder.Action<global::Shop.Restock, global::Shop.CancelArgs, global::LittleMonkeyGene.NoResult>(\"Restock\"");
    }

    // The generated files of the two contexts of SharedSupplier.
    private static (string Shop, string Zoo) ShopAndZoo(GeneratorRun run)
        => (run.Generated.Single(g => g.Contains("class ShopContextApi", StringComparison.Ordinal)),
            run.Generated.Single(g => g.Contains("class ZooContextApi", StringComparison.Ordinal)));

    // A record factory that no OperationArgumentException.Guard<T>( wraps.
    [System.Text.RegularExpressions.GeneratedRegex(@"(?<!Guard<[^>]+>\()static v => new ")]
    private static partial System.Text.RegularExpressions.Regex UnguardedRecordFactory();
}
