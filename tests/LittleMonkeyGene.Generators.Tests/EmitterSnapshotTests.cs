using static LittleMonkeyGene.Generators.Tests.GeneratorHarness;

namespace LittleMonkeyGene.Generators.Tests;

/// <summary>
/// Pins the whole <c>{Context}Api.g.cs</c> file the API emitter writes, so that a change to how the emitter is
/// organised cannot change a byte of what it writes.
/// </summary>
public class EmitterSnapshotTests
{
    // One context with a direct, a base-type, a derived-type and a scoped hook, write hooks of several kinds with
    // [HookOrder], an authorizer, a caller context, an operation whose types pass the compile-time check and one whose
    // result record holds an entity, and ConfigureApi.
    private const string Context = """
        namespace Shop
        {
            using System.Linq;

            public interface ITenantOwned { int TenantId { get; } }

            public class Category
            {
                public int Id { get; set; }
                public string Name { get; set; } = "";
                public List<Product> Products { get; set; } = new();
            }

            public class Product : ITenantOwned
            {
                public int Id { get; set; }
                public string Name { get; set; } = "";
                public double Price { get; set; }
                public bool Discontinued { get; set; }
                public int TenantId { get; set; }
                public int CategoryId { get; set; }
                public Category Category { get; set; } = null!;
            }

            public class SpecialProduct : Product
            {
                public bool Special { get; set; }
            }

            [ApiContext]
            public class ShopContext : DbContext, IConfigureApi<ShopContext>
            {
                public ShopContext(DbContextOptions<ShopContext> options) : base(options) { }
                public DbSet<Category> Categories => Set<Category>();
                public DbSet<Product> Products => Set<Product>();
                public static void ConfigureApi(ApiConfiguration<ShopContext> api) => api.NestedOnly(db => db.Products);
            }

            public sealed class TenantFilter : IFilter<ITenantOwned>
            {
                public Expression<Func<ITenantOwned, bool>> Filter(ReadContext context) => e => e.TenantId == 1;
            }

            public sealed class ActiveOnlyFilter : IFilter<Product>, IScoped<Product>
            {
                public static void Scope(FilterScope<Product> scope) => scope.AtRoot();
                public Expression<Func<Product, bool>> Filter(ReadContext context) => p => !p.Discontinued;
            }

            public sealed class SpecialOnlyFilter : IFilter<SpecialProduct>
            {
                public Expression<Func<SpecialProduct, bool>> Filter(ReadContext context) => p => p.Special;
            }

            public sealed class CategoryAuthorizer : IAuthorize<Category>
            {
                public ValueTask<HookResult> Authorize(AuthorizeContext context) => HookResult.Continue;
            }

            [HookOrder(-10)]
            public sealed class ProductStamp : IBeforeInsert<Product>, IValidate<Product>, IAfterDeleteCommitted<Product>
            {
                public ValueTask<HookResult> BeforeInsert(Product item, WriteContext<Product> context) => HookResult.Continue;
                public ValueTask<HookResult> Validate(Product item, WriteContext<Product> context) => HookResult.Continue;
                public ValueTask AfterDeleteCommitted(Product item, WriteContext<Product> context) => default;
            }

            [HookOrder(5)]
            public sealed class TenantStamp : IBeforeUpdate<ITenantOwned>
            {
                public ValueTask<HookResult> BeforeUpdate(ITenantOwned item, WriteContext<ITenantOwned> context) => HookResult.Continue;
            }

            public sealed record Tenant(int Id);

            public sealed class TenantContext : ICallerContext<Tenant>
            {
                public ValueTask Apply(Tenant value, System.Threading.CancellationToken cancellationToken) => default;
            }

            public sealed record CheapArgs(double Below);

            public sealed class Cheap : IFunction<CheapArgs, IQueryable<Product>>
            {
                public IQueryable<Product> Invoke(CheapArgs args, FunctionContext context)
                    => context.Query.Set<Product>().Where(p => p.Price < args.Below);
            }

            // An entity inside a result record fails the compile-time check (LMG023), so the core keeps scanning.
            public sealed record Best(Product Top);

            public sealed class BestProduct : IFunction<NoArgs, Best>
            {
                public Best Invoke(NoArgs args, FunctionContext context) => new(context.Query.Set<Product>().First());
            }
        }

        """;

    // A hook library for an entity the context does not expose: the hook is listed but registers nothing here.
    private const string Parts = """
        namespace Parts
        {
            public sealed class Part
            {
                public int Id { get; set; }
            }

            public sealed class PartFilter : IFilter<Part>
            {
                public Expression<Func<Part, bool>> Filter(ReadContext context) => p => p.Id > 0;
            }
        }

        """;

    [Fact]
    public void Snapshot_of_a_context_api()
    {
        var library = BuildLibrary("Parts", generate: true, [], Parts);

        var run = RunWithReferences([library.Reference], Context);

        run.Problems.Should().BeEmpty();
        var api = run.Driver.GetRunResult().GeneratedTrees
            .Should().ContainSingle(t => t.FilePath.EndsWith("Shop.ShopContextApi.g.cs", StringComparison.Ordinal)).Subject
            .GetText(TestContext.Current.CancellationToken).ToString();
        api.Should().Be("""
            // <auto-generated/>
            #nullable enable annotations

            #pragma warning disable CS0612, CS0618

            namespace Shop
            {
                /// <summary>
                /// Generated wiring of the API hooks for <see cref="global::Shop.ShopContext"/>. Every hook and entity is
                /// named directly, so nothing is discovered at run time.
                /// </summary>
                [global::System.CodeDom.Compiler.GeneratedCode("LittleMonkeyGene.Generators", "1.0")]
                public static partial class ShopContextApi
                {
                    /// <summary>
                    /// Registers the hook classes of this project and those its references list, the hook table, the entity table
                    /// and the in-process API. The OData and GraphQL adapters check the hook table against the real model when
                    /// the host starts; a host that uses only the in-process API calls <c>ValidateShopContextApi</c> at
                    /// startup itself.
                    /// </summary>
                    /// <param name="services">The service collection to add to.</param>
                    /// <returns>The same service collection.</returns>
                    public static global::Microsoft.Extensions.DependencyInjection.IServiceCollection AddShopContextApi(this global::Microsoft.Extensions.DependencyInjection.IServiceCollection services)
                    {
                        global::Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddScoped<global::Shop.ActiveOnlyFilter>(services);
                        global::Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddScoped<global::Shop.BestProduct>(services);
                        global::Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddScoped<global::Shop.CategoryAuthorizer>(services);
                        global::Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddScoped<global::Shop.Cheap>(services);
                        global::Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddScoped<global::Shop.ProductStamp>(services);
                        global::Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddScoped<global::Shop.SpecialOnlyFilter>(services);
                        global::Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddScoped<global::Shop.TenantContext>(services);
                        global::Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddScoped<global::Shop.TenantFilter>(services);
                        global::Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddScoped<global::Shop.TenantStamp>(services);
                        global::Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton(
                            services,
                            new global::LittleMonkeyGene.EntityTable<global::Shop.ShopContext>(Sets));
                        global::Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton(
                            services,
                            new global::LittleMonkeyGene.OperationTable<global::Shop.ShopContext>(static () =>
                            [
                            new global::LittleMonkeyGene.OperationEntry<global::LittleMonkeyGene.NoArgs>(
                                "BestProduct",
                                typeof(global::Shop.BestProduct),
                                null,
                                [],
                                [
                                    new global::LittleMonkeyGene.RecordEntry<global::Shop.Best>([new global::LittleMonkeyGene.RecordMember<global::Shop.Best>("Top", typeof(global::Shop.Product), false, false, typeof(global::Shop.Product), static r => r.Top)], null),
                                ],
                                false,
                                static v => global::LittleMonkeyGene.NoArgs.Value),
                            new global::LittleMonkeyGene.OperationEntry<global::Shop.CheapArgs>(
                                "Cheap",
                                typeof(global::Shop.Cheap),
                                null,
                                [
                                    new global::LittleMonkeyGene.ParameterEntry("Below", typeof(double), false, false, null),
                                ],
                                [],
                                false,
                                global::LittleMonkeyGene.OperationArgumentException.Guard<global::Shop.CheapArgs>(static v => new global::Shop.CheapArgs((double)v["Below"]!))),
                            ]));
                        global::LittleMonkeyGene.ApiModelServiceCollectionExtensions.AddApiModel<global::Shop.ShopContext>(services, static () => BuildModel());
                        global::LittleMonkeyGene.InProcessApiServiceCollectionExtensions.AddInProcessApi<global::Shop.ShopContext>(services);
                        return services;
                    }

                    /// <summary>
                    /// Checks the generated hook table against the real model of the context and fails with every fault at once.
                    /// The OData and GraphQL adapters run this check when the host starts. A host that uses only the in-process
                    /// API calls it at startup itself. When the application registers logging, the check logs once what is worth
                    /// knowing, such as a hook a referenced assembly lists that matches no entity of the context.
                    /// </summary>
                    /// <param name="services">The application's service provider.</param>
                    public static void ValidateShopContextApi(this global::System.IServiceProvider services)
                    {
                        using var scope = global::Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.CreateScope(services);
                        var context = global::Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<global::Shop.ShopContext>(scope.ServiceProvider);
                        var loggers = global::Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetService<global::Microsoft.Extensions.Logging.ILoggerFactory>(services);
                        global::LittleMonkeyGene.ApiModelValidator.Validate(global::Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<global::LittleMonkeyGene.ApiModel>(services), context.Model, loggers?.CreateLogger("LittleMonkeyGene"));
                    }

                    /// <summary>
                    /// Builds the hook table for the entities and hooks known at compile time.
                    /// </summary>
                    /// <returns>The hook table.</returns>
                    public static global::LittleMonkeyGene.ApiModel BuildModel()
                    {
                        var builder = new global::LittleMonkeyGene.ApiModelBuilder();
                        builder.Sets(Sets());
                        builder.Entity<global::Shop.Category>(static entity => entity
                            .Authorize<global::Shop.CategoryAuthorizer>());
                        builder.Entity<global::Shop.Product>(static entity => entity
                            .ScopedFilter<global::Shop.ActiveOnlyFilter>()
                            .BeforeInsert<global::Shop.ProductStamp>(order: -10)
                            .Validate<global::Shop.ProductStamp>(order: -10)
                            .AfterDeleteCommitted<global::Shop.ProductStamp>(order: -10)
                            .DerivedFilter<global::Shop.SpecialProduct, global::Shop.SpecialOnlyFilter>()
                            .BaseFilter<global::Shop.ITenantOwned, global::Shop.TenantFilter>()
                            .BaseBeforeUpdate<global::Shop.ITenantOwned, global::Shop.TenantStamp>(order: 5));
                        builder.CallerContext<global::Shop.Tenant, global::Shop.TenantContext>();
                        builder.Function<global::Shop.BestProduct, global::LittleMonkeyGene.NoArgs, global::Shop.Best>("BestProduct");
                        builder.Function<global::Shop.Cheap, global::Shop.CheapArgs, global::System.Linq.IQueryable<global::Shop.Product>>("Cheap", static op => op.ResultCheckedAtCompileTime());
                        builder.UnusedReferencedHook("Parts.PartFilter", "Parts", nameof(global::Shop.ShopContext));
                        builder.Configure(static record => global::LittleMonkeyGene.ApiConfiguration.Run<global::Shop.ShopContext>(record));
                        return builder.Build();
                    }

                    /// <summary>
                    /// Lists the entity sets of the context with their properties and navigations, for the entity table and the
                    /// hook table alike. Each call builds new entries.
                    /// </summary>
                    /// <returns>The entries of the entity sets.</returns>
                    private static global::System.Collections.Generic.IReadOnlyList<global::LittleMonkeyGene.EntitySetEntry> Sets() =>
                        [
                            new global::LittleMonkeyGene.EntitySetEntry<global::Shop.Category>(
                                "Categories",
                                static () => new global::Shop.Category(),
                                static () => new global::Shop.Category(),
                                [
                                    new global::LittleMonkeyGene.PropertyEntry<global::Shop.Category, int>("Id", static e => e.Id, static e => e.Id, static (e, v) => e.Id = v),
                                    new global::LittleMonkeyGene.PropertyEntry<global::Shop.Category, string>("Name", static e => e.Name, static e => e.Name, static (e, v) => e.Name = v),
                                ],
                                [
                                    new global::LittleMonkeyGene.CollectionEntry<global::Shop.Category, global::Shop.Product>("Products", static e => e.Products, static e => e.Products),
                                ]),
                            new global::LittleMonkeyGene.EntitySetEntry<global::Shop.Product>(
                                "Products",
                                static () => new global::Shop.Product(),
                                static () => new global::Shop.Product(),
                                [
                                    new global::LittleMonkeyGene.PropertyEntry<global::Shop.Product, int>("Id", static e => e.Id, static e => e.Id, static (e, v) => e.Id = v),
                                    new global::LittleMonkeyGene.PropertyEntry<global::Shop.Product, string>("Name", static e => e.Name, static e => e.Name, static (e, v) => e.Name = v),
                                    new global::LittleMonkeyGene.PropertyEntry<global::Shop.Product, double>("Price", static e => e.Price, static e => e.Price, static (e, v) => e.Price = v),
                                    new global::LittleMonkeyGene.PropertyEntry<global::Shop.Product, bool>("Discontinued", static e => e.Discontinued, static e => e.Discontinued, static (e, v) => e.Discontinued = v),
                                    new global::LittleMonkeyGene.PropertyEntry<global::Shop.Product, int>("TenantId", static e => e.TenantId, static e => e.TenantId, static (e, v) => e.TenantId = v),
                                    new global::LittleMonkeyGene.PropertyEntry<global::Shop.Product, int>("CategoryId", static e => e.CategoryId, static e => e.CategoryId, static (e, v) => e.CategoryId = v),
                                ],
                                [
                                    new global::LittleMonkeyGene.ReferenceEntry<global::Shop.Product, global::Shop.Category>("Category", static e => e.Category, static e => e.Category),
                                ]),
                        ];

                    /// <summary>
                    /// Invokes the function <see cref="global::Shop.BestProduct"/> as one operation.
                    /// </summary>
                    /// <param name="caller">The caller the operation runs for.</param>
                    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
                    /// <returns>The result, or the problem that stopped the operation.</returns>
                    public static global::System.Threading.Tasks.Task<global::LittleMonkeyGene.ApiResult<global::Shop.Best>> BestProductAsync(this global::LittleMonkeyGene.ApiCaller<global::Shop.ShopContext> caller, global::System.Threading.CancellationToken cancellationToken = default)
                        => caller.InvokeOperationAsync<global::Shop.Best>("BestProduct", null, null, null, global::LittleMonkeyGene.NoArgs.Value, cancellationToken);

                    /// <summary>
                    /// Starts a query over the result of the function <see cref="global::Shop.Cheap"/>.
                    /// </summary>
                    /// <param name="caller">The caller the operation runs for.</param>
                    /// <param name="args">The arguments.</param>
                    /// <returns>A query over the function's result; nothing runs until a terminal call.</returns>
                    public static global::LittleMonkeyGene.ApiQuery<global::Shop.Product> Cheap(this global::LittleMonkeyGene.ApiCaller<global::Shop.ShopContext> caller, global::Shop.CheapArgs args)
                        => caller.ComposeOperation<global::Shop.Product>("Cheap", null, null, args);

                    /// <summary>Passes a <see cref="global::Shop.Tenant"/> to the caller context classes of this operation.</summary>
                    public static global::LittleMonkeyGene.ApiCaller<global::Shop.ShopContext> For(this global::LittleMonkeyGene.ApiCaller<global::Shop.ShopContext> caller, global::Shop.Tenant value)
                        => caller.With(value);

                    /// <summary>Passes a <see cref="global::Shop.Tenant"/> to the caller context classes of this request.</summary>
                    /// <param name="values">The values of the request.</param>
                    /// <param name="value">The value.</param>
                    /// <returns>The same values, for chaining.</returns>
                    public static global::LittleMonkeyGene.CallerValues<global::Shop.ShopContext> Add(this global::LittleMonkeyGene.CallerValues<global::Shop.ShopContext> values, global::Shop.Tenant value)
                        => values.With<global::Shop.Tenant>(value);
                }
            }

            """.Replace("\r\n", "\n"));
    }
}
