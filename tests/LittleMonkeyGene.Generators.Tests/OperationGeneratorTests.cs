using Microsoft.CodeAnalysis;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using static LittleMonkeyGene.Generators.Tests.GeneratorHarness;

namespace LittleMonkeyGene.Generators.Tests;

public sealed class OperationGeneratorTests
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
                    var price = await caller.PriceOfAsync(3, cancellationToken);
                    var summary = await caller.SummaryAsync(caller.Query<Product>().Where(p => p.Price < 10), cancellationToken);
                    var discontinued = await caller.DiscontinueAsync(1, cancellationToken);
                    var after = await caller.Cheap(new CheapArgs(10)).ToListAsync(cancellationToken);
                    var withdrawn = await caller.WithdrawAsync(new CancelArgs("old"), cancellationToken: cancellationToken);
                    var missing = await caller.PriceOfAsync(42, cancellationToken);
                    return string.Join(
                        " | ",
                        count.Value,
                        string.Join(",", cheap.Value.Select(p => p.Name)),
                        price.Value,
                        summary.Value,
                        discontinued.IsSuccess + ":" + (discontinued.Value is null),
                        string.Join(",", after.Value.Select(p => p.Name)),
                        withdrawn.Value,
                        missing.Problem?.Kind);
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
    public void OperationName_attribute_overrides_the_name()
    {
        var text = Run(Model, Operations).Single;

        text.Should().Contain("(\"Withdraw\", static op => op.ResultCheckedAtCompileTime());");
        text.Should().NotContain("\"DiscontinueAll\"");
        text.Should().Contain("new global::LittleMonkeyGene.OperationEntry<global::Shop.CancelArgs>(\n                    \"Withdraw\",");
        text.Should().Contain(" WithdrawAsync(this ");
    }

    [Fact]
    public void Operation_authorizer_is_registered_on_the_operation()
    {
        var text = Run(Model, Operations).Single;

        text.Should().Contain("(\"Discontinue\", static op => op.ResultCheckedAtCompileTime().Authorize<global::Shop.DiscontinueAuthorizer>());");
        text.Should().Contain("TryAddScoped<global::Shop.DiscontinueAuthorizer>(services)");
        EntityBlock(text, "Products").Should().NotContain("DiscontinueAuthorizer");
        EntityBlock(text, "Categories").Should().NotContain("DiscontinueAuthorizer");
    }

    [Fact]
    public void Args_factory_uses_the_primary_constructor()
    {
        var text = Run(Model, Operations).Single;

        text.Should().Contain("static v => new global::Shop.CancelArgs((string)v[\"Reason\"]!)");
        text.Should().Contain("new global::LittleMonkeyGene.ParameterEntry(\"Reason\", typeof(string), false, false, null)");
        text.Should().Contain("static v => global::LittleMonkeyGene.NoArgs.Value");
    }

    [Fact]
    public void Args_factory_uses_an_object_initializer_with_nested_records_and_collections()
    {
        var text = Run(Model, Operations).Single;

        text.Should().Contain("static v => new global::Shop.SearchArgs { Name = (string)v[\"Name\"]!, Limit = (v.TryGetValue(\"Limit\", out var value1) ? (int?)value1 : null)");
        text.Should().Contain("Tags = [.. global::System.Linq.Enumerable.Cast<string>((global::System.Collections.IEnumerable)v[\"Tags\"]!)]");
        text.Should().Contain("Price = (v.TryGetValue(\"Price\", out var value4) ? (global::Shop.Window?)value4 : null)");
        text.Should().NotContain("Shout =");
        text.Should().Contain("new global::LittleMonkeyGene.ParameterEntry(\"Limit\", typeof(int), true, false, null)");
        text.Should().Contain("new global::LittleMonkeyGene.ParameterEntry(\"Ids\", typeof(int), true, true, null)");
        text.Should().Contain("new global::LittleMonkeyGene.ParameterEntry(\"Price\", typeof(global::Shop.Window), true, false, typeof(global::Shop.Window))");
        text.Should().Contain("new global::LittleMonkeyGene.ParameterEntry(\"Windows\", typeof(global::Shop.Window), false, true, typeof(global::Shop.Window))");
        text.Should().Contain("new global::LittleMonkeyGene.RecordEntry<global::Shop.Window>(");
        text.Should().Contain("new global::LittleMonkeyGene.RecordMember<global::Shop.Window>(\"To\", typeof(double), true, false, null, static r => r.To)");
        text.Should().Contain("static v => new global::Shop.Window((double)v[\"From\"]!, (v.TryGetValue(\"To\", out var value1) ? (double?)value1 : null))");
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

        text.Should().Contain($"public static global::System.Threading.Tasks.Task<global::LittleMonkeyGene.ApiResult<global::Shop.Product?>> DiscontinueAsync(this {Context} caller, object key, global::System.Threading.CancellationToken cancellationToken = default)");
        text.Should().Contain($"public static global::LittleMonkeyGene.ApiQuery<global::Shop.Product> Cheap(this {Context} caller, global::Shop.CheapArgs args)");
        text.Should().Contain($"public static global::LittleMonkeyGene.ApiQuery<global::Shop.Product> Siblings(this {Context} caller, object key)");
        text.Should().Contain($"CountCheapAsync(this {Context} caller, global::Shop.CheapArgs args, global::System.Threading.CancellationToken cancellationToken = default)");
        text.Should().Contain($"SummaryAsync(this {Context} caller, global::LittleMonkeyGene.ApiQuery<global::Shop.Product>? entities = null, global::System.Threading.CancellationToken cancellationToken = default)");
        text.Should().Contain($"WithdrawAsync(this {Context} caller, global::Shop.CancelArgs args, global::LittleMonkeyGene.ApiQuery<global::Shop.Product>? entities = null, global::System.Threading.CancellationToken cancellationToken = default)");
        text.Should().NotContain(" CheapAsync(");
        text.Should().NotContain(" Siblings" + "Async(");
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

        result.Should().Be("2 | Hammer,Saw | 90 | PriceSummary { Min = 5, Max = 8 } | True:True | Saw | 2 | NotFound");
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
}
