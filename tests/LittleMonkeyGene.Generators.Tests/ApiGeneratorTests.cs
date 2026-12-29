using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using static LittleMonkeyGene.Generators.Tests.GeneratorHarness;

namespace LittleMonkeyGene.Generators.Tests;

public partial class ApiGeneratorTests
{
    private const string Filter = "public Expression<Func<Product, bool>> Filter(ReadContext context) => p => true;";
    private const string AsyncFilter = "public ValueTask<Expression<Func<Product, bool>>> FilterAsync(ReadContext context) => new(p => true);";
    private const string Tenant = "public sealed record Tenant(int Id);";
    private const string Apply = "public ValueTask Apply(Tenant value, System.Threading.CancellationToken cancellationToken) => default;";
    private const string ConfigureCall = "builder.Configure(static record => global::LittleMonkeyGene.ApiConfiguration.Run<global::Shop.ShopContext>(record));";
    private const string Scope = "public static void Scope(FilterScope<Product> scope) => scope.AtRoot();";

    private const string Audit = """
        namespace Shop
        {
            public class AuditTrail : IBeforeInsert<ITenantOwned>, IAfterDeleteCommitted<ITenantOwned>
            {
                public ValueTask<HookResult> BeforeInsert(ITenantOwned item, WriteContext<ITenantOwned> context) => HookResult.Continue;
                public ValueTask AfterDeleteCommitted(ITenantOwned item, WriteContext<ITenantOwned> context) => default;
            }
        }
        """;

    [Fact]
    public void Output_compiles()
    {
        var run = Run(Model);
        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("class ShopContextApi");
        run.Single.Should().Contain("global::LittleMonkeyGene.ApiModelServiceCollectionExtensions.AddApiModel<global::Shop.ShopContext>(services, static () => BuildModel());");
    }

    [Fact]
    public void No_context_no_wiring()
        => Run(Model.Replace("[ApiContext]", string.Empty)).Single.Should().Contain("LittleMonkeyGeneHooks(").And.NotContain("ShopContextApi");

    [Fact]
    public void Entities_and_navigations_are_emitted()
    {
        var text = Run(Model).Single;
        text.Should().Contain("builder.Sets(Sets());");
        text.Should().Contain("private static global::System.Collections.Generic.IReadOnlyList<global::LittleMonkeyGene.EntitySetEntry> Sets() =>");
        text.Should().Contain("new global::LittleMonkeyGene.EntityTable<global::Shop.ShopContext>(Sets)");
        TableEntityBlock(text, "Categories").Should().Contain("CollectionEntry<global::Shop.Category, global::Shop.Product>(\"Products\"");
        TableEntityBlock(text, "Products").Should().Contain("ReferenceEntry<global::Shop.Product, global::Shop.Category>(\"Category\"");
        text.Split("new global::LittleMonkeyGene.EntitySetEntry<").Should().HaveCount(3, "the sets are written once, for the table and the model");
        text.Should().NotContain("(\"Categories\", static entity").And.NotContain("(\"Products\", static entity");
        text.Should().NotContain("builder.Collection<").And.NotContain("builder.Reference<");
    }

    [Fact]
    public void An_entity_without_hooks_needs_no_entity_call()
    {
        var run = Run("""
            namespace Farm
            {
                public class Hen { public int Id { get; set; } public Hen? Mother { get; set; } }

                [ApiContext]
                public class FarmContext : DbContext
                {
                    public FarmContext(DbContextOptions<FarmContext> options) : base(options) { }
                    public DbSet<Hen> Hens => Set<Hen>();
                }
            }
            """);
        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("builder.Sets(Sets());").And.NotContain("builder.Entity<");
        TableEntityBlock(run.Single, "Hens").Should().Contain("ReferenceEntry<global::Farm.Hen, global::Farm.Hen>(\"Mother\"");
        TableAndModelAgree(run, "Farm.FarmContext");
    }

    [Fact]
    public void Direct_filter_is_emitted()
    {
        var run = Run(Model, "namespace Shop { public class F : IFilter<Product> { " + Filter + " } }");
        run.Problems.Should().BeEmpty();
        EntityBlock(run.Single, "Products").Should().Contain(".Filter<global::Shop.F>()");
        EntityBlockOrEmpty(run.Single, "Categories").Should().NotContain("global::Shop.F>");
    }

    [Fact]
    public void Scoped_filter_is_emitted()
        => EntityBlock(Run(Model).Single, "Products").Should().Contain(".ScopedFilter<global::Shop.ActiveOnlyFilter>()");

    [Fact]
    public void Async_and_scoped_async_are_emitted()
    {
        var run = Run(
            Model,
            "namespace Shop { public class A1 : IAsyncFilter<Product> { " + AsyncFilter + " } public class A2 : IAsyncFilter<Product>, IScoped<Product> { " + Scope + AsyncFilter + " } }");
        run.Problems.Should().BeEmpty();
        var block = EntityBlock(run.Single, "Products");
        block.Should().Contain(".AsyncFilter<global::Shop.A1>()");
        block.Should().Contain(".ScopedAsyncFilter<global::Shop.A2>()");
    }

    [Fact]
    public void Base_filter_is_emitted_per_matching_entity()
    {
        var text = Run(Model).Single;
        EntityBlock(text, "Products").Should().Contain(".BaseFilter<global::Shop.ITenantOwned, global::Shop.TenantFilter>()");
        EntityBlockOrEmpty(text, "Categories").Should().NotContain("TenantFilter");
    }

    [Fact]
    public void Scoped_base_filter_is_emitted()
    {
        const string source = """
            namespace Shop
            {
                public class S1 : IFilter<ITenantOwned>, IScoped<ITenantOwned>
                {
                    public static void Scope(FilterScope<ITenantOwned> scope) => scope.Via<Category>(c => c.Products);
                    public Expression<Func<ITenantOwned, bool>> Filter(ReadContext context) => e => true;
                }

                public class S2 : IAsyncFilter<ITenantOwned>, IScoped<ITenantOwned>
                {
                    public static void Scope(FilterScope<ITenantOwned> scope) => scope.AtRoot();
                    public ValueTask<Expression<Func<ITenantOwned, bool>>> FilterAsync(ReadContext context) => new(e => true);
                }
            }
            """;
        var run = Run(Model, source);
        run.Problems.Should().BeEmpty();
        var block = EntityBlock(run.Single, "Products");
        block.Should().Contain(".ScopedBaseFilter<global::Shop.ITenantOwned, global::Shop.S1>()");
        block.Should().Contain(".ScopedBaseAsyncFilter<global::Shop.ITenantOwned, global::Shop.S2>()");
        EntityBlockOrEmpty(run.Single, "Categories").Should().NotContain("global::Shop.S1>").And.NotContain("global::Shop.S2>");
    }

    [Fact]
    public void Base_step_is_registered_on_each_entity()
    {
        var run = Run(Model, Audit);
        run.Problems.Should().BeEmpty();
        var block = EntityBlock(run.Single, "Products");
        block.Should().Contain(".BaseBeforeInsert<global::Shop.ITenantOwned, global::Shop.AuditTrail>()");
        block.Should().Contain(".BaseAfterDeleteCommitted<global::Shop.ITenantOwned, global::Shop.AuditTrail>()");
        EntityBlockOrEmpty(run.Single, "Categories").Should().NotContain("AuditTrail");
    }

    [Fact]
    public void Base_step_order_is_passed_to_the_registration()
    {
        var run = Run(Model, Audit.Replace("public class AuditTrail", "[HookOrder(-5)] public class AuditTrail"));
        run.Problems.Should().BeEmpty();
        EntityBlock(run.Single, "Products").Should().Contain(".BaseBeforeInsert<global::Shop.ITenantOwned, global::Shop.AuditTrail>(order: -5)");
    }

    [Fact]
    public void Base_authorizer_is_registered()
    {
        var run = Run(Model, "namespace Shop { public class Gate : IAuthorize<ITenantOwned> { public ValueTask<HookResult> Authorize(AuthorizeContext context) => HookResult.Continue; } }");
        run.Problems.Should().BeEmpty();
        EntityBlock(run.Single, "Products").Should().Contain(".BaseAuthorize<global::Shop.ITenantOwned, global::Shop.Gate>()");
    }

    [Fact]
    public void Authorizer_and_filter_on_object_are_registered_on_every_entity()
    {
        const string source = """
            namespace Shop
            {
                public class Everyone : IAuthorize<object> { public ValueTask<HookResult> Authorize(AuthorizeContext context) => HookResult.Continue; }
                public class Visible : IFilter<object> { public Expression<Func<object, bool>> Filter(ReadContext context) => e => true; }
                public class Stamp : IBeforeInsert<object> { public ValueTask<HookResult> BeforeInsert(object item, WriteContext<object> context) => HookResult.Continue; }
            }
            """;
        var run = Run(Model, source);
        run.Problems.Should().BeEmpty();
        foreach (var set in new[] { "Categories", "Products" })
        {
            var block = EntityBlock(run.Single, set);
            block.Should().Contain(".BaseAuthorize<object, global::Shop.Everyone>()");
            block.Should().Contain(".BaseFilter<object, global::Shop.Visible>()");
            block.Should().Contain(".BaseBeforeInsert<object, global::Shop.Stamp>()");
        }
    }

    [Fact]
    public void Hook_on_object_is_registered_on_derived_and_base_entities()
    {
        var run = Run(Zoo, "namespace Zoo { public class Everyone : IAuthorize<object> { public ValueTask<HookResult> Authorize(AuthorizeContext context) => HookResult.Continue; } }");
        run.Problems.Should().BeEmpty();
        EntityBlock(run.Single, "Animals").Should().Contain(".BaseAuthorize<object, global::Zoo.Everyone>()");
        EntityBlock(run.Single, "Dogs").Should().Contain(".BaseAuthorize<object, global::Zoo.Everyone>()");
    }

    [Fact]
    public void Authorizer_on_a_type_between_two_entities_is_registered_on_the_derived_entity()
    {
        var run = Run(Zoo.Replace("public class Dog : Animal", "public class Mammal : Animal { } public class Dog : Mammal"), """
            namespace Zoo
            {
                public class MammalGate : IAuthorize<Mammal> { public ValueTask<HookResult> Authorize(AuthorizeContext context) => HookResult.Continue; }
            }
            """);
        run.Problems.Should().BeEmpty();
        EntityBlock(run.Single, "Dogs").Should().Contain(".BaseAuthorize<global::Zoo.Mammal, global::Zoo.MammalGate>()");
        EntityBlockOrEmpty(run.Single, "Animals").Should().NotContain("MammalGate");
    }

    [Fact]
    public void Source_is_registered()
    {
        var run = Run(Model, "namespace Shop { public sealed class ProductView : IQuerySource<Product> { public System.Linq.IQueryable<Product> Source(ReadContext context) => context.DbContext.Set<Product>(); } }");

        run.Problems.Should().BeEmpty();
        Regex.Count(run.Single, Regex.Escape("TryAddScoped<global::Shop.ProductView>(services);")).Should().Be(1);
        EntityBlock(run.Single, "Products").Should().Contain(".Source<global::Shop.ProductView>()");
        EntityBlockOrEmpty(run.Single, "Categories").Should().NotContain("ProductView");
    }

    [Theory]
    [InlineData("ITenantOwned")]
    [InlineData("object")]
    [InlineData("Animal")]
    [InlineData("Dog")]
    public void Source_not_on_an_exposed_entity_is_not_registered(string argument)
    {
        // Animal is a base class of the exposed Dog, Dog derives from the exposed Animal: LMG038 reports each, and
        // nothing registers them, neither directly nor through a base or derived form.
        var model = argument switch
        {
            "Animal" => Zoo.Replace("public DbSet<Animal> Animals => Set<Animal>();", string.Empty, StringComparison.Ordinal),
            "Dog" => Zoo.Replace("public DbSet<Dog> Dogs => Set<Dog>();", string.Empty, StringComparison.Ordinal),
            _ => Model,
        };
        var ns = argument is "Animal" or "Dog" ? "Zoo" : "Shop";
        var run = Run(model, $"namespace {ns} {{ public sealed class Wide : IQuerySource<{argument}> {{ public System.Linq.IQueryable<{argument}> Source(ReadContext context) => context.DbContext.Set<{argument}>(); }} }}");

        run.Problems.Should().BeEmpty();
        run.Single.Should().NotContain(".Source<").And.NotContain("TryAddScoped<global::" + ns + ".Wide>");
    }

    [Fact]
    public void Hook_with_direct_and_base_registrations_is_added_once()
    {
        const string source = """
            namespace Shop
            {
                public class Both : IBeforeInsert<Product>, IBeforeInsert<ITenantOwned>
                {
                    public ValueTask<HookResult> BeforeInsert(Product item, WriteContext<Product> context) => HookResult.Continue;
                    public ValueTask<HookResult> BeforeInsert(ITenantOwned item, WriteContext<ITenantOwned> context) => HookResult.Continue;
                }
            }
            """;
        var run = Run(Model, source);
        run.Problems.Should().BeEmpty();
        var text = run.Single;
        BothRegistration().Count(text).Should().Be(1);
        var block = EntityBlock(text, "Products");
        block.Should().Contain(".BeforeInsert<global::Shop.Both>()");
        block.Should().Contain(".BaseBeforeInsert<global::Shop.ITenantOwned, global::Shop.Both>()");

        // The registrations are sorted by kind, then by the type argument's full name, not by declaration order:
        // Product is declared first, but global::Shop.ITenantOwned sorts before global::Shop.Product.
        block.IndexOf(".BaseBeforeInsert<global::Shop.ITenantOwned, global::Shop.Both>()", StringComparison.Ordinal)
            .Should().BeLessThan(block.IndexOf(".BeforeInsert<global::Shop.Both>()", StringComparison.Ordinal));
        EntityBlock(Run(Model, source).Single, "Products").Should().Be(block);
    }

    [Fact]
    public async Task Output_compiles_and_runs()
    {
        var run = RunDiagnosingDocumentation(Model, """
            namespace Shop
            {
                using System.Threading;
                using Microsoft.Extensions.DependencyInjection;

                public sealed class Stamp : IBeforeInsert<ITenantOwned>
                {
                    public ValueTask<HookResult> BeforeInsert(ITenantOwned item, WriteContext<ITenantOwned> context)
                    {
                        ((Product)item).Name += "!";
                        return HookResult.Continue;
                    }
                }

                public static class Runtime
                {
                    public static async Task<string> RunAsync(Action<DbContextOptionsBuilder> database, CancellationToken cancellationToken)
                    {
                        var services = new ServiceCollection();
                        services.AddDbContext<ShopContext>(database);
                        services.AddShopContextApi();
                        using var provider = services.BuildServiceProvider();
                        using var scope = provider.CreateScope();
                        scope.ServiceProvider.GetRequiredService<ShopContext>().Database.EnsureCreated();
                        var caller = provider.GetRequiredService<IApi<ShopContext>>().For(new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity("test")));
                        var category = await caller.InsertAsync(new Category { Id = 1, Name = "Tools" }, cancellationToken);
                        var result = await caller.InsertAsync(new Product { Id = 1, Name = "Hammer", CategoryId = 1 }, cancellationToken);
                        return category.IsSuccess + ":" + result.IsSuccess + ":" + result.Value.Name;
                    }
                }
            }
            """);
        run.Problems.Should().BeEmpty();
        var runAsync = Load(run).GetType("Shop.Runtime", throwOnError: true)!.GetMethod("RunAsync")!;
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var database = new Action<DbContextOptionsBuilder>(options => options.UseSqlite(connection));

        var result = await (Task<string>)runAsync.Invoke(null, [database, TestContext.Current.CancellationToken])!;

        result.Should().Be("True:True:Hammer!");
    }

    [Fact]
    public void Write_hooks_are_emitted()
    {
        var run = Run(Model, """
            namespace Shop
            {
                public class H1 : IAuthorize<Product> { public ValueTask<HookResult> Authorize(AuthorizeContext context) => HookResult.Continue; }
                public class H2 : IBeforeInsert<Product> { public ValueTask<HookResult> BeforeInsert(Product item, WriteContext<Product> context) => HookResult.Continue; }
                public class H3 : IValidate<Product> { public ValueTask<HookResult> Validate(Product item, WriteContext<Product> context) => HookResult.Continue; }
                public class H4 : IAroundInsert<Product> { public ValueTask<HookResult> AroundInsert(Product item, WriteContext<Product> context, WriteStep next) => next(); }
                public class H5 : IAfterInsert<Product> { public ValueTask<HookResult> AfterInsert(Product item, WriteContext<Product> context) => HookResult.Continue; }
                public class H6 : IAfterInsertCommitted<Product> { public ValueTask AfterInsertCommitted(Product item, WriteContext<Product> context) => default; }
            }
            """);
        run.Problems.Should().BeEmpty();
        var block = EntityBlock(run.Single, "Products");
        block.Should().Contain(".Authorize<global::Shop.H1>()");
        block.Should().Contain(".BeforeInsert<global::Shop.H2>()");
        block.Should().Contain(".Validate<global::Shop.H3>()");
        block.Should().Contain(".AroundInsert<global::Shop.H4>()");
        block.Should().Contain(".AfterInsert<global::Shop.H5>()");
        block.Should().Contain(".AfterInsertCommitted<global::Shop.H6>()");
    }

    [Fact]
    public void Hook_order_is_passed_to_the_registration()
    {
        var run = Run(Model, """
            namespace Shop
            {
                [HookOrder(-10)]
                public class Early : IBeforeInsert<Product> { public ValueTask<HookResult> BeforeInsert(Product item, WriteContext<Product> context) => HookResult.Continue; }
            }
            """);
        run.Problems.Should().BeEmpty();
        EntityBlock(run.Single, "Products").Should().Contain(".BeforeInsert<global::Shop.Early>(order: -10)");
    }

    [Fact]
    public void Emits_update_and_delete_hooks_with_their_order()
    {
        var run = Run(Model, """
            namespace Shop
            {
                [HookOrder(2)]
                public class UpdateHook : IBeforeUpdate<Product> { public ValueTask<HookResult> BeforeUpdate(Product item, WriteContext<Product> context) => HookResult.Continue; }
                public class DeleteHook : IAroundDelete<Product> { public ValueTask<HookResult> AroundDelete(Product item, WriteContext<Product> context, WriteStep next) => next(); }
            }
            """);
        run.Problems.Should().BeEmpty();
        var block = EntityBlock(run.Single, "Products");
        block.Should().Contain(".BeforeUpdate<global::Shop.UpdateHook>(order: 2)");
        block.Should().Contain(".AroundDelete<global::Shop.DeleteHook>()");
    }

    [Theory]
    [InlineData("IBeforeUpdate", "public ValueTask<HookResult> BeforeUpdate(Product item, WriteContext<Product> context) => HookResult.Continue;")]
    [InlineData("IAroundUpdate", "public ValueTask<HookResult> AroundUpdate(Product item, WriteContext<Product> context, WriteStep next) => next();")]
    [InlineData("IAfterUpdate", "public ValueTask<HookResult> AfterUpdate(Product item, WriteContext<Product> context) => HookResult.Continue;")]
    [InlineData("IAfterUpdateCommitted", "public ValueTask AfterUpdateCommitted(Product item, WriteContext<Product> context) => default;")]
    [InlineData("IBeforeDelete", "public ValueTask<HookResult> BeforeDelete(Product item, WriteContext<Product> context) => HookResult.Continue;")]
    [InlineData("IAroundDelete", "public ValueTask<HookResult> AroundDelete(Product item, WriteContext<Product> context, WriteStep next) => next();")]
    [InlineData("IAfterDelete", "public ValueTask<HookResult> AfterDelete(Product item, WriteContext<Product> context) => HookResult.Continue;")]
    [InlineData("IAfterDeleteCommitted", "public ValueTask AfterDeleteCommitted(Product item, WriteContext<Product> context) => default;")]
    public void Each_update_and_delete_hook_kind_is_emitted(string hookInterface, string member)
    {
        var run = Run(Model, $$"""
            namespace Shop
            {
                public class Hook : {{hookInterface}}<Product> { {{member}} }
            }
            """);
        run.Problems.Should().BeEmpty();
        EntityBlock(run.Single, "Products").Should().Contain($".{hookInterface[1..]}<global::Shop.Hook>()");
    }

    [Fact]
    public void Hooks_are_registered_once()
    {
        var run = Run(Model, """
            namespace Shop
            {
                public class Both : IValidate<Product>, IBeforeInsert<Product>
                {
                    public ValueTask<HookResult> BeforeInsert(Product item, WriteContext<Product> context) => HookResult.Continue;
                    public ValueTask<HookResult> Validate(Product item, WriteContext<Product> context) => HookResult.Continue;
                }
            }
            """);
        run.Problems.Should().BeEmpty();
        BothRegistration().Matches(run.Single).Should().ContainSingle();
    }

    [Fact]
    public void Nested_internal_and_global_namespace_hooks_compile()
    {
        var run = Run(Model, """
            public class GlobalHook : IFilter<Shop.Product> { public Expression<Func<Shop.Product, bool>> Filter(ReadContext context) => p => true; }
            namespace Shop
            {
                internal class InternalHook : IFilter<Product> { public Expression<Func<Product, bool>> Filter(ReadContext context) => p => true; }
                public class Outer
                {
                    public class NestedHook : IFilter<Product> { public Expression<Func<Product, bool>> Filter(ReadContext context) => p => true; }
                }
            }
            """);
        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("TryAddScoped<global::GlobalHook>");
        run.Single.Should().Contain("TryAddScoped<global::Shop.InternalHook>");
        run.Single.Should().Contain("TryAddScoped<global::Shop.Outer.NestedHook>");
    }

    [Fact]
    public void Explicitly_implemented_scope_compiles()
    {
        var run = Run(Model, "namespace Shop { public class E : IFilter<Product>, IScoped<Product> { static void IScoped<Product>.Scope(FilterScope<Product> scope) => scope.AtRoot(); " + Filter + " } }");
        run.Problems.Should().BeEmpty();
        EntityBlock(run.Single, "Products").Should().Contain(".ScopedFilter<global::Shop.E>()");
    }

    [Fact]
    public void One_class_two_entities()
    {
        var run = Run(Model, """
            namespace Shop
            {
                public class Two : IFilter<Product>, IFilter<Category>
                {
                    Expression<Func<Product, bool>> IFilter<Product>.Filter(ReadContext context) => p => true;
                    Expression<Func<Category, bool>> IFilter<Category>.Filter(ReadContext context) => c => true;
                }
            }
            """);
        run.Problems.Should().BeEmpty();
        EntityBlock(run.Single, "Products").Should().Contain(".Filter<global::Shop.Two>()");
        EntityBlock(run.Single, "Categories").Should().Contain(".Filter<global::Shop.Two>()");
    }

    [Fact]
    public void Collection_shapes_are_recognised()
    {
        var run = Run(Model.Replace(
            "public List<Product> Products { get; set; } = new();",
            "public List<Product> Products { get; set; } = new(); public ICollection<Product> More { get; set; } = new List<Product>(); public IReadOnlyCollection<Product> Fixed { get; set; } = new List<Product>(); public string[] Tags { get; set; } = Array.Empty<string>();"));
        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("CollectionEntry<global::Shop.Category, global::Shop.Product>(\"More\"");
        run.Single.Should().Contain("CollectionEntry<global::Shop.Category, global::Shop.Product>(\"Fixed\"");
        run.Single.Should().NotContain("CollectionEntry<global::Shop.Category, string>", "an array of a non-entity type is not a navigation");
        TableEntityBlock(run.Single, "Categories").Should().Contain("PropertyEntry<global::Shop.Category, string[]>(\"Tags\"");
    }

    [Fact]
    public void Abstract_and_generic_hooks_are_skipped()
    {
        var run = Run(Model, "namespace Shop { public abstract class AbstractHook : IFilter<Product> { " + Filter + " } public class GenericHook<T> : IFilter<Product> { " + Filter + " } }");
        run.Problems.Should().BeEmpty();
        run.Single.Should().NotContain("AbstractHook");
        run.Single.Should().NotContain("GenericHook");
    }

    [Fact]
    public void Record_hook_is_wired()
    {
        var run = Run(Model, "namespace Shop { public sealed record R(ICurrentTenant Tenant) : IFilter<Product> { " + Filter + " } }");
        run.Problems.Should().BeEmpty();
        EntityBlock(run.Single, "Products").Should().Contain(".Filter<global::Shop.R>()");
        run.Single.Should().Contain("TryAddScoped<global::Shop.R>");
    }

    [Fact]
    public void Keyword_navigation_name_compiles()
    {
        var run = Run(Model.Replace(
            "public List<Product> Products { get; set; } = new();",
            "public List<Product> Products { get; set; } = new(); public List<Product> @event { get; set; } = new();"));
        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("CollectionEntry<global::Shop.Category, global::Shop.Product>(\"event\", static e => e.@event, static e => e.@event)");
    }

    [Fact]
    public void Nullable_navigations_compile()
    {
        var run = Run(Model.Replace(
            "public List<Product> Products { get; set; } = new();",
            "public List<Product> Products { get; set; } = new(); public List<Product>? Maybe { get; set; } public ICollection<Product?> Holes { get; set; } = new List<Product?>();")
            .Replace("public Category Category { get; set; } = null!;", "public Category? Category { get; set; }"));
        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("\"Maybe\"");
        run.Single.Should().Contain("\"Holes\"");
        run.Single.Should().Contain("ReferenceEntry<global::Shop.Product, global::Shop.Category>(\"Category\"");
    }

    [Fact]
    public void Generic_context_produces_no_output()
    {
        var run = Run("namespace Shop { public class Thing { public int Id { get; set; } } [ApiContext] public class Db<T> : DbContext { public DbSet<Thing> Things => Set<Thing>(); } }");
        run.Problems.Should().BeEmpty();
        run.Generated.Should().BeEmpty();
    }

    [Fact]
    public void Same_named_contexts_in_two_namespaces_both_generate()
    {
        var run = Run(
            "namespace One { public class Thing { public int Id { get; set; } } [ApiContext] public class Db : DbContext { public DbSet<Thing> Things => Set<Thing>(); } }",
            "namespace Two { public class Thing { public int Id { get; set; } } [ApiContext] public class Db : DbContext { public DbSet<Thing> Things => Set<Thing>(); } }");
        run.Problems.Should().BeEmpty();
        run.Generated.Should().HaveCount(2);
    }

    [Fact]
    public void File_local_hook_is_skipped()
    {
        var run = Run(Model, "namespace Shop { file class FileHook : IFilter<Product> { " + Filter + " } }");
        run.Problems.Should().BeEmpty();
        run.Single.Should().NotContain("FileHook");
    }

    [Fact]
    public void Edit_to_a_hook_body_does_not_rerun_emission()
    {
        var first = Run(Model);
        var tree = first.InputTrees.Single();
        var text = tree.GetText(TestContext.Current.CancellationToken).ToString().Replace("p => !p.Discontinued", "p => p.Discontinued == false");
        var edited = first.Inputs
            .ReplaceSyntaxTree(tree, CSharpSyntaxTree.ParseText(text, cancellationToken: TestContext.Current.CancellationToken));
        var second = first.Driver.RunGenerators(edited, TestContext.Current.CancellationToken).GetRunResult();
        var reasons = second.Results.Single().TrackedOutputSteps
            .SelectMany(step => step.Value)
            .SelectMany(step => step.Outputs)
            .Select(output => output.Reason)
            .ToArray();
        reasons.Should().NotBeEmpty();
        reasons.Should().OnlyContain(
            reason => reason == IncrementalStepRunReason.Cached || reason == IncrementalStepRunReason.Unchanged,
            "an edit that does not change the model must not re-run emission");
    }

    [Fact]
    public void Derived_filter_is_emitted_on_base_entity()
    {
        var run = Run(Zoo, """
            namespace Zoo
            {
                public class DogFilter : IFilter<Dog> { public Expression<Func<Dog, bool>> Filter(ReadContext context) => d => !d.Dangerous; }
                public class DogFilterAsync : IAsyncFilter<Dog> { public ValueTask<Expression<Func<Dog, bool>>> FilterAsync(ReadContext context) => new(d => !d.Dangerous); }
            }
            """);
        run.Problems.Should().BeEmpty();
        var animals = EntityBlock(run.Single, "Animals");
        animals.Should().Contain(".DerivedFilter<global::Zoo.Dog, global::Zoo.DogFilter>()");
        animals.Should().Contain(".DerivedAsyncFilter<global::Zoo.Dog, global::Zoo.DogFilterAsync>()");
        EntityBlock(run.Single, "Dogs").Should().Contain(".Filter<global::Zoo.DogFilter>()");
    }

    [Fact]
    public void Entity_base_class_changed_in_another_tree_updates_derived_filter_wiring()
    {
        var first = Run(Zoo, "namespace Zoo { public class DogFilter : IFilter<Dog> { public Expression<Func<Dog, bool>> Filter(ReadContext context) => d => !d.Dangerous; } }");
        EntityBlock(first.Single, "Animals").Should().Contain(".DerivedFilter<global::Zoo.Dog, global::Zoo.DogFilter>()");

        // Dog stops deriving from Animal in the model's tree; the hook's tree is untouched.
        var (generated, _) = Rerun(first, 0, text => text.Replace("public class Dog : Animal { ", "public class Dog { public int Id { get; set; } "));

        EntityBlockOrEmpty(generated.Should().ContainSingle().Subject, "Animals").Should().NotContain("DerivedFilter");
    }

    [Fact]
    public void Caller_value_visibility_changed_in_another_tree_updates_the_overload()
    {
        var first = Run(Model, "namespace Shop { " + Tenant + " }", "namespace Shop { " + Caller("TenantContext", "Tenant") + " }");
        first.Single.Should().Contain("public static global::LittleMonkeyGene.ApiCaller<global::Shop.ShopContext> For(");

        var (generated, _) = Rerun(first, 1, text => text.Replace("public sealed record Tenant", "internal sealed record Tenant"));

        generated.Should().ContainSingle().Which.Should().Contain("internal static global::LittleMonkeyGene.ApiCaller<global::Shop.ShopContext> For(");
    }

    [Fact]
    public void Output_is_deterministic()
    {
        var hooks = "namespace Shop { public class Zed : IFilter<Product> { " + Filter + " } public class Abe : IFilter<Product> { " + Filter + " } }";
        var text = Run(Model, hooks).Single;
        text.IndexOf("Filter<global::Shop.Abe>", StringComparison.Ordinal).Should().BeLessThan(text.IndexOf("Filter<global::Shop.Zed>", StringComparison.Ordinal));
        text.IndexOf("\"Categories\"", StringComparison.Ordinal).Should().BeLessThan(text.IndexOf("\"Products\"", StringComparison.Ordinal));
    }

    [Fact]
    public void Unrelated_edit_does_not_rerun_emission()
    {
        var first = Run(Model);
        var edited = first.Inputs
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText("class Unrelated { }", cancellationToken: TestContext.Current.CancellationToken));
        var second = first.Driver.RunGenerators(edited, TestContext.Current.CancellationToken).GetRunResult();
        var reasons = second.Results.Single().TrackedOutputSteps
            .SelectMany(step => step.Value)
            .SelectMany(step => step.Outputs)
            .Select(output => output.Reason)
            .ToArray();
        reasons.Should().NotBeEmpty();
        reasons.Should().OnlyContain(
            reason => reason == IncrementalStepRunReason.Cached || reason == IncrementalStepRunReason.Unchanged,
            "an edit that does not change the model must not re-run emission");
    }

    [Fact]
    public void Caller_context_is_registered()
    {
        var run = Run(Model, "namespace Shop { " + Tenant + " public sealed class TenantContext : ICallerContext<Tenant> { " + Apply + " } }");
        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("CallerContext<global::Shop.Tenant, global::Shop.TenantContext>()");
        run.Single.Should().Contain("TryAddScoped<global::Shop.TenantContext>(services)");
        run.Single.Should().Contain("AddInProcessApi<global::Shop.ShopContext>(services)");
    }

    [Fact]
    public void Optional_caller_context_passes_the_flag()
    {
        var run = Run(Model, "namespace Shop { " + Tenant + " [OptionalCallerContext] public sealed class TenantContext : ICallerContext<Tenant> { " + Apply + " } }");
        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("CallerContext<global::Shop.Tenant, global::Shop.TenantContext>(optional: true)");
    }

    [Fact]
    public void Class_with_two_value_types_is_registered_per_type_and_once_as_service()
    {
        var run = Run(Model, "namespace Shop { " + Tenant + " public sealed record Region(int Id); public sealed class Both : ICallerContext<Tenant>, ICallerContext<Region> { " + Apply + " public ValueTask Apply(Region value, System.Threading.CancellationToken cancellationToken) => default; } }");
        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("CallerContext<global::Shop.Region, global::Shop.Both>()");
        run.Single.Should().Contain("CallerContext<global::Shop.Tenant, global::Shop.Both>()");
        run.Single.IndexOf("TryAddScoped<global::Shop.Both>", StringComparison.Ordinal)
            .Should().Be(run.Single.LastIndexOf("TryAddScoped<global::Shop.Both>", StringComparison.Ordinal));
    }

    [Fact]
    public void Abstract_caller_context_is_not_registered()
    {
        var run = Run(Model, "namespace Shop { " + Tenant + " public abstract class TenantContext : ICallerContext<Tenant> { " + Apply + " } }");
        run.Problems.Should().BeEmpty();
        run.Single.Should().NotContain("TenantContext");
    }

    [Fact]
    public void Adding_an_unrelated_class_keeps_the_output_cached()
    {
        var first = Run(Model, "namespace Shop { " + Tenant + " public sealed class TenantContext : ICallerContext<Tenant> { " + Apply + " } }");
        var edited = first.Output.AddSyntaxTrees(CSharpSyntaxTree.ParseText("class Unrelated : System.IDisposable { public void Dispose() { } }", cancellationToken: TestContext.Current.CancellationToken));
        var second = first.Driver.RunGenerators(edited, TestContext.Current.CancellationToken).GetRunResult();
        var reasons = second.Results.Single().TrackedOutputSteps
            .SelectMany(step => step.Value)
            .SelectMany(step => step.Outputs)
            .Select(output => output.Reason)
            .ToArray();
        reasons.Should().NotBeEmpty();
        reasons.Should().OnlyContain(
            reason => reason == IncrementalStepRunReason.Cached || reason == IncrementalStepRunReason.Unchanged,
            "an unrelated class must not re-run emission");
    }

    [Fact]
    public void For_overload_is_emitted_per_value_type()
    {
        var run = Run(Model, "namespace Shop { " + Tenant + " public sealed record Region(int Id); " + Caller("TenantContext", "Tenant") + Caller("RegionContext", "Region") + " }");
        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("public static global::LittleMonkeyGene.ApiCaller<global::Shop.ShopContext> For(this global::LittleMonkeyGene.ApiCaller<global::Shop.ShopContext> caller, global::Shop.Tenant value)");
        run.Single.Should().Contain("caller, global::Shop.Region value)");
        run.Single.IndexOf("global::Shop.Region value", StringComparison.Ordinal).Should().BeLessThan(run.Single.IndexOf("global::Shop.Tenant value", StringComparison.Ordinal));
    }

    [Fact]
    public void Concrete_subclass_of_a_generic_hook_base_is_registered_and_the_base_is_not()
    {
        var source = "namespace Shop { public abstract class StampBase<T> : IBeforeInsert<T> where T : class { public ValueTask<HookResult> BeforeInsert(T item, WriteContext<T> context) => HookResult.Continue; } "
            + "public sealed class ProductStamp : StampBase<Product> { } }";
        var run = Run(Model, source);
        run.Problems.Should().BeEmpty();
        EntityBlock(run.Single, "Products").Should().Contain(".BeforeInsert<global::Shop.ProductStamp>(");
        run.Single.Should().NotContain("StampBase");
    }

    [Fact]
    public void Tuple_value_types_that_differ_in_element_names_share_one_for_overload()
    {
        // The run time looks caller context classes up by the value's type, which has no element names; two overloads
        // that differ only in them would not compile (CS0111).
        var source = "namespace Shop { public sealed class AContext : ICallerContext<(int A, int B)> { public ValueTask Apply((int A, int B) value, System.Threading.CancellationToken cancellationToken) => default; } "
            + "public sealed class XContext : ICallerContext<(int X, int Y)> { public ValueTask Apply((int X, int Y) value, System.Threading.CancellationToken cancellationToken) => default; } }";
        var run = Run(Model, source);
        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("CallerContext<(int, int), global::Shop.AContext>()");
        run.Single.Should().Contain("CallerContext<(int, int), global::Shop.XContext>()");
        var overload = "For(this global::LittleMonkeyGene.ApiCaller<global::Shop.ShopContext> caller, (int, int) value)";
        run.Single.Should().Contain(overload);
        run.Single.IndexOf(overload, StringComparison.Ordinal).Should().Be(run.Single.LastIndexOf(overload, StringComparison.Ordinal));
    }

    [Fact]
    public void No_for_overload_for_claims_principal()
    {
        var run = Run(Model, "namespace Shop { " + Caller("PrincipalContext", "System.Security.Claims.ClaimsPrincipal") + " }");
        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("CallerContext<global::System.Security.Claims.ClaimsPrincipal, global::Shop.PrincipalContext>()");
        run.Single.Should().NotContain(" For(this");
    }

    [Fact]
    public void Internal_value_type_gives_internal_overload()
    {
        var run = Run(Model, "namespace Shop { internal sealed record Secret(int Id); " + Caller("SecretContext", "Secret", "internal") + " }");
        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("internal static global::LittleMonkeyGene.ApiCaller<global::Shop.ShopContext> For(");
    }

    [Fact]
    public void Nested_value_type_in_other_namespace_compiles()
    {
        var run = Run(Model, "namespace Other { public static class Outer { public sealed record Inner(int Id); } } namespace Shop { " + Caller("InnerContext", "Other.Outer.Inner") + " }");
        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("global::Other.Outer.Inner value)");
    }

    [Fact]
    public void Two_classes_for_one_value_type_give_one_overload()
    {
        var run = Run(Model, "namespace Shop { " + Tenant + Caller("A", "Tenant") + Caller("B", "Tenant") + " }");
        run.Problems.Should().BeEmpty();
        run.Single.Split("caller, global::Shop.Tenant value)").Should().HaveCount(2);
        run.Single.Split("values, global::Shop.Tenant value)").Should().HaveCount(2);
    }

    [Fact]
    public void For_with_a_value_without_class_does_not_compile()
    {
        var run = Run(Model, "namespace Shop { " + Tenant + Caller("TenantContext", "Tenant") + " public static class User { public static void Use(IApi<ShopContext> api) { api.For(new System.Security.Claims.ClaimsPrincipal()).For(42); } } }");
        run.Problems.Should().Contain(p => p.Contains("CS1503") || p.Contains("CS1929"));
    }

    [Fact]
    public void Same_named_attribute_in_another_namespace_is_ignored()
    {
        var run = Run(Model, "namespace Other { public sealed class OptionalCallerContextAttribute : System.Attribute { } } namespace Shop { " + Tenant + " [Other.OptionalCallerContext] public sealed class TenantContext : ICallerContext<Tenant> { " + Apply + " } }");
        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("CallerContext<global::Shop.Tenant, global::Shop.TenantContext>()");
        run.Single.Should().NotContain("optional: true");
    }

    [Fact]
    public void Hook_and_caller_context_is_registered_once_as_service()
    {
        var run = Run(Model, "namespace Shop { " + Tenant + " public sealed class Both : ICallerContext<Tenant>, IFilter<Product> { " + Apply + " " + Filter + " } }");
        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("CallerContext<global::Shop.Tenant, global::Shop.Both>()");
        run.Single.Should().Contain(".Filter<global::Shop.Both>()");
        run.Single.IndexOf("TryAddScoped<global::Shop.Both>", StringComparison.Ordinal)
            .Should().Be(run.Single.LastIndexOf("TryAddScoped<global::Shop.Both>", StringComparison.Ordinal));
    }

    [Fact]
    public void Generic_value_type_gets_valid_doc_comment()
    {
        var run = Run(Model, "namespace Shop { public sealed class ListContext : ICallerContext<IReadOnlyList<int>> { public ValueTask Apply(IReadOnlyList<int> value, System.Threading.CancellationToken cancellationToken) => default; } }");
        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("<c>global::System.Collections.Generic.IReadOnlyList&lt;int&gt;</c>");
        run.Single.Should().NotContain("cref=\"global::System.Collections.Generic.IReadOnlyList");
        run.Single.Should().Contain("For(this global::LittleMonkeyGene.ApiCaller<global::Shop.ShopContext> caller, global::System.Collections.Generic.IReadOnlyList<int> value)");
    }

    [Fact]
    public void Public_value_type_with_internal_context_gives_internal_overload()
    {
        var run = Run(Model.Replace("public class ShopContext", "internal class ShopContext"), "namespace Shop { " + Tenant + Caller("TenantContext", "Tenant") + " }");
        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("internal static global::LittleMonkeyGene.ApiCaller<global::Shop.ShopContext> For(");
    }

    [Fact]
    public void Public_context_nested_in_an_internal_class_gives_internal_overload()
    {
        var run = Run(NestedInInternalClass(Model), "namespace Shop { " + Tenant + Caller("TenantContext", "Tenant") + " }");
        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("internal static global::LittleMonkeyGene.ApiCaller<global::Shop.Outer.ShopContext> For(");
    }

    [Fact]
    public void Same_named_contexts_nested_in_different_types_get_distinct_names()
    {
        var run = Run(TwoNestedContexts);
        run.Problems.Should().BeEmpty();
        run.Driver.GetRunResult().GeneratedTrees.Select(t => Path.GetFileName(t.FilePath))
            .Should().BeEquivalentTo("Shop.A_DbApi.g.cs", "Shop.B_DbApi.g.cs");
        run.Generated.Should().ContainSingle(g => g.Contains("public static partial class A_DbApi", StringComparison.Ordinal) && g.Contains("AddA_DbApi(", StringComparison.Ordinal));
        run.Generated.Should().ContainSingle(g => g.Contains("public static partial class B_DbApi", StringComparison.Ordinal) && g.Contains("ValidateB_DbApi(", StringComparison.Ordinal));
    }

    [Fact]
    public void Top_level_context_keeps_its_generated_names()
    {
        var run = Run(Model);
        run.Driver.GetRunResult().GeneratedTrees.Should().ContainSingle().Which.FilePath.Should().EndWith("Shop.ShopContextApi.g.cs");
        run.Single.Should().Contain("static partial class ShopContextApi").And.Contain("AddShopContextApi(");
    }

    [Theory]
    [InlineData("public class Outer { [ApiContext] private class Db : DbContext { public DbSet<Thing> Things => Set<Thing>(); } }")]
    [InlineData("[ApiContext] file class Db : DbContext { public DbSet<Thing> Things => Set<Thing>(); }")]
    public void Context_generated_code_cannot_name_produces_no_output(string context)
    {
        var run = Run("namespace Shop { public class Thing { public int Id { get; set; } } " + context + " }");
        run.Problems.Should().BeEmpty();
        run.Generated.Should().BeEmpty();
    }

    [Fact]
    public void Value_type_with_non_public_type_argument_gives_internal_overload()
    {
        var run = Run(Model, "namespace Shop { internal sealed record Secret(int Id); " + Caller("SecretsContext", "List<Secret>", "internal") + " }");
        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("internal static global::LittleMonkeyGene.ApiCaller<global::Shop.ShopContext> For(");
    }

    [Fact]
    public void Obsolete_caller_context_does_not_break_the_generated_file()
    {
        var run = Run(Model, "namespace Shop { [System.Obsolete] public sealed record Old(int Id); [System.Obsolete] " + Caller("OldContext", "Old") + " }");
        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("#pragma warning disable CS0612, CS0618");
    }

    [Fact]
    public void Obsolete_hook_does_not_break_the_generated_file()
    {
        var run = Run(Model, "namespace Shop { [System.Obsolete] public sealed class OldHook : IFilter<Product> { " + Filter + " } }");
        run.Problems.Should().BeEmpty();
    }

    [Fact]
    public void Claims_principal_derived_value_type_gets_no_for_overload_but_stays_registered()
    {
        var run = Run(Model, "namespace Shop { public class Admin : System.Security.Claims.ClaimsPrincipal { } " + Caller("AdminContext", "Admin") + " }");
        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("CallerContext<global::Shop.Admin, global::Shop.AdminContext>()");
        run.Single.Should().NotContain("For(this");
    }

    [Fact]
    public void Generated_documentation_has_no_cref_or_markup_problems()
    {
        var run = RunDiagnosingDocumentation(
            Model,
            "namespace Shop { " + Tenant + " " + Caller("TenantContext", "Tenant") + " " + Caller("ListContext", "IReadOnlyList<int>") + " }");
        run.Single.Should().Contain("<c>global::System.Collections.Generic.IReadOnlyList&lt;int&gt;</c>");
        run.Problems.Where(p => p.Contains("CS1570") || p.Contains("CS1574") || p.Contains("CS1584")).Should().BeEmpty();
    }

    [Fact]
    public void Emits_the_entity_table()
    {
        var run = Run(Model);
        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("global::LittleMonkeyGene.EntityTable<global::Shop.ShopContext>(");
        run.Single.Split("new global::LittleMonkeyGene.EntitySetEntry<").Should().HaveCount(3, "there is one entry per set");
        var products = TableEntityBlock(run.Single, "Products");
        products.Should().Contain("new global::LittleMonkeyGene.PropertyEntry<global::Shop.Product, double>(\"Price\", static e => e.Price, static e => e.Price, static (e, v) => e.Price = v)");
        products.Should().Contain("new global::LittleMonkeyGene.ReferenceEntry<global::Shop.Product, global::Shop.Category>(\"Category\", static e => e.Category, static e => e.Category)");
        products.Should().Contain("static () => new global::Shop.Product(),");
        TableEntityBlock(run.Single, "Categories").Should().Contain("new global::LittleMonkeyGene.CollectionEntry<global::Shop.Category, global::Shop.Product>(\"Products\", static e => e.Products, static e => e.Products)");
    }

    [Fact]
    public void An_entity_without_a_parameterless_constructor_gets_no_factories()
    {
        var run = Run(Model.Replace("public class Category\n    {", "public class Category\n    {\n        public Category(int id) => Id = id;", StringComparison.Ordinal));
        run.Problems.Should().BeEmpty();
        var block = TableEntityBlock(run.Single, "Categories");
        block.Split("null, // Not creatable: the type has no accessible parameterless constructor.").Should().HaveCount(3, "neither the template nor the factory is written");
        TableEntityBlock(run.Single, "Products").Should().NotContain("Not creatable");
    }

    [Fact]
    public void Emits_caller_value_overloads_on_CallerValues()
    {
        var run = Run(Model, "namespace Shop { " + Tenant + Caller("TenantContext", "Tenant") + " internal sealed record Secret(int Id); " + Caller("SecretContext", "Secret", "internal") + " }");
        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain(
            "public static global::LittleMonkeyGene.CallerValues<global::Shop.ShopContext> Add(this global::LittleMonkeyGene.CallerValues<global::Shop.ShopContext> values, global::Shop.Tenant value)\n"
            + "            => values.With<global::Shop.Tenant>(value);");
        run.Single.Should().Contain("internal static global::LittleMonkeyGene.CallerValues<global::Shop.ShopContext> Add(this global::LittleMonkeyGene.CallerValues<global::Shop.ShopContext> values, global::Shop.Secret value)");
    }

    [Fact]
    public void Caller_value_overload_on_CallerValues_is_documented()
    {
        var run = RunDiagnosingDocumentation(Model, "namespace Shop { " + Tenant + Caller("TenantContext", "Tenant") + " }");
        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("""

                    /// <summary>Passes a <see cref="global::Shop.Tenant"/> to the caller context classes of this request.</summary>
                    /// <param name="values">The values of the request.</param>
                    /// <param name="value">The value.</param>
                    /// <returns>The same values, for chaining.</returns>
                    public static global::LittleMonkeyGene.CallerValues<global::Shop.ShopContext> Add(this global::LittleMonkeyGene.CallerValues<global::Shop.ShopContext> values, global::Shop.Tenant value)
                        => values.With<global::Shop.Tenant>(value);

            """.Replace("\r\n", "\n"));
    }

    [Fact]
    public void No_caller_value_overload_for_claims_principal()
    {
        var run = Run(Model, "namespace Shop { " + Caller("PrincipalContext", "System.Security.Claims.ClaimsPrincipal") + " }");
        run.Problems.Should().BeEmpty();
        run.Single.Should().NotContain(" Add(this");
    }

    [Fact]
    public void The_generated_code_compiles_without_warnings()
    {
        var run = RunDiagnosingDocumentation(
            Model
                .Replace("public class Category\n    {", "public class Category\n    {\n        public required string Code { get; init; }\n        public string Shout => Name.ToUpperInvariant();\n        public int @event { get; set; }", StringComparison.Ordinal)
                .Replace("public Category Category { get; set; } = null!;", "public Category? Category { get; set; } public string? Note { get; set; } public List<Product>? Related { get; set; } public ICollection<Product?> Holes { get; set; } = new List<Product?>();", StringComparison.Ordinal),
            "namespace Shop { " + Tenant + Caller("TenantContext", "Tenant") + Caller("ListContext", "IReadOnlyList<int>") + " }");
        run.Problems.Should().BeEmpty();
        var categories = TableEntityBlock(run.Single, "Categories");
        categories.Should().Contain("null, // Not creatable: the type has required members.");
        categories.Should().Contain("(\"Code\", static e => e.Code, static e => e.Code, null)");
        categories.Should().Contain("(\"Shout\", static e => e.Shout, static e => e.Shout, null)");
        categories.Should().Contain("(\"event\", static e => e.@event, static e => e.@event, static (e, v) => e.@event = v)");
        TableEntityBlock(run.Single, "Products").Should().Contain("PropertyEntry<global::Shop.Product, string?>(\"Note\"");
    }

    [Fact]
    public void Registering_the_API_twice_keeps_one_table()
    {
        var run = Run(Model);
        run.Problems.Should().BeEmpty();
        var assembly = Load(run);
        var context = assembly.GetType("Shop.ShopContext", throwOnError: true)!;
        var add = assembly.GetType("Shop.ShopContextApi", throwOnError: true)!.GetMethod("AddShopContextApi")!;
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();

        add.Invoke(null, [services]);
        add.Invoke(null, [services]);

        services.Should().ContainSingle(d => d.ServiceType == typeof(EntityTable<>).MakeGenericType(context));
    }

    [Fact]
    public void The_table_and_the_model_agree()
        => TableAndModelAgree(Run(Model, "namespace Shop { public class F : IFilter<Product> { " + Filter + " } }"), "Shop.ShopContext");

    [Fact]
    public void The_table_and_the_model_agree_on_inherited_navigations()
        => TableAndModelAgree(
            Run(Zoo.Replace(
                "public class Animal { public int Id { get; set; } }",
                "public class Person { public int Id { get; set; } public List<Animal> Pets { get; set; } = new(); }\n    public class Animal { public int Id { get; set; } public Person? Owner { get; set; } }",
                StringComparison.Ordinal)
                .Replace("public DbSet<Dog> Dogs => Set<Dog>();", "public DbSet<Dog> Dogs => Set<Dog>();\n        public DbSet<Person> People => Set<Person>();", StringComparison.Ordinal)),
            "Zoo.ZooContext");

    [Fact]
    public void Each_read_of_the_sets_makes_new_entries()
    {
        var run = Run(Model);
        run.Problems.Should().BeEmpty();
        var sets = Load(run).GetType("Shop.ShopContextApi", throwOnError: true)!
            .GetMethod("Sets", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var first = (IReadOnlyList<EntitySetEntry>)sets.Invoke(null, null)!;
        var second = (IReadOnlyList<EntitySetEntry>)sets.Invoke(null, null)!;

        second.Should().NotBeSameAs(first);
        second.Select(static s => s.Name).Should().Equal(first.Select(static s => s.Name));
        second.Should().AllSatisfy(entry => first.Should().NotContain(entry));
    }

    [Fact]
    public void Navigations_are_not_properties()
    {
        var text = Run(Model).Single;
        text.Should().NotContain("PropertyEntry<global::Shop.Product, global::Shop.Category>");
        text.Should().NotContain("PropertyEntry<global::Shop.Category, global::System.Collections.Generic.List<global::Shop.Product>>");
    }

    [Fact]
    public void Read_only_and_init_properties_get_no_setter()
    {
        var run = Run(Model.Replace(
            "public bool Discontinued { get; set; }",
            "public bool Discontinued { get; init; } public string Label => Name; public int Stock { get; private set; } public int Rank { get; internal set; }",
            StringComparison.Ordinal));
        run.Problems.Should().BeEmpty();
        var block = TableEntityBlock(run.Single, "Products");
        block.Should().Contain("PropertyEntry<global::Shop.Product, bool>(\"Discontinued\", static e => e.Discontinued, static e => e.Discontinued, null)");
        block.Should().Contain("PropertyEntry<global::Shop.Product, string>(\"Label\", static e => e.Label, static e => e.Label, null)");
        block.Should().Contain("PropertyEntry<global::Shop.Product, int>(\"Stock\", static e => e.Stock, static e => e.Stock, null)");
        block.Should().Contain("PropertyEntry<global::Shop.Product, int>(\"Rank\", static e => e.Rank, static e => e.Rank, null)");
        block.Should().Contain("PropertyEntry<global::Shop.Product, double>(\"Price\", static e => e.Price, static e => e.Price, static (e, v) => e.Price = v)");
    }

    [Fact]
    public void Members_that_cannot_be_described_are_skipped()
    {
        var run = Run(Model.Replace(
            "public bool Discontinued { get; set; }",
            """
            public bool Discontinued { get; set; }
            public static int Shared { get; set; }
            public int this[int i] => i;
            internal int Hidden { get; set; }
            public int WriteOnly { set { } }
            public int Protected { protected get; set; }
            public System.ReadOnlySpan<byte> Bytes => default;
            private int store;
            public ref int ByRef => ref store;
            int ITenantOwned.TenantId => TenantId;
            """,
            StringComparison.Ordinal));
        run.Problems.Should().BeEmpty();
        var block = TableEntityBlock(run.Single, "Products");
        block.Should().NotContainAny("\"Shared\"", "\"this[]\"", "\"Item\"", "\"Hidden\"", "\"WriteOnly\"", "\"Protected\"", "\"Bytes\"", "\"ByRef\"", "ITenantOwned");
        block.Should().Contain("\"TenantId\"");
    }

    [Fact]
    public void Properties_keep_declaration_order_with_inherited_ones_first()
    {
        var run = Run(Zoo);
        run.Problems.Should().BeEmpty();
        var block = TableEntityBlock(run.Single, "Dogs");
        block.IndexOf("\"Id\"", StringComparison.Ordinal).Should().BeLessThan(block.IndexOf("\"Dangerous\"", StringComparison.Ordinal));
        block.Should().Contain("PropertyEntry<global::Zoo.Dog, int>(\"Id\"");
    }

    [Fact]
    public void Hidden_property_is_described_once_with_the_derived_type()
    {
        var run = Run(Zoo.Replace(
            "public class Dog : Animal { public bool Dangerous { get; set; } }",
            "public class Dog : Animal { public bool Dangerous { get; set; } public new long Id { get; set; } }",
            StringComparison.Ordinal));
        run.Problems.Should().BeEmpty();
        var block = TableEntityBlock(run.Single, "Dogs");
        block.Should().Contain("PropertyEntry<global::Zoo.Dog, long>(\"Id\"");
        block.Split("(\"Id\"").Should().HaveCount(2);
    }

    [Fact]
    public void Non_public_hider_hides_the_public_member_it_hides()
    {
        var run = Run(Zoo
            .Replace("public class Animal { public int Id { get; set; } }", "public class Animal { public int Id { get; set; } public string Name { get; set; } = \"\"; public Animal? Mother { get; set; } }", StringComparison.Ordinal)
            .Replace("public class Dog : Animal { public bool Dangerous { get; set; } }", "public class Dog : Animal { public bool Dangerous { get; set; } internal new int Name { get; set; } internal new Dog? Mother { get; set; } }", StringComparison.Ordinal));
        run.Problems.Should().BeEmpty();
        var animal = TableEntityBlock(run.Single, "Animals");
        animal.Should().Contain("(\"Name\"").And.Contain("ReferenceEntry<global::Zoo.Animal, global::Zoo.Animal>(\"Mother\"");
        var dog = TableEntityBlock(run.Single, "Dogs");
        dog.Should().NotContain("\"Name\"").And.NotContain("\"Mother\"");
    }

    [Fact]
    public void Tuple_typed_property_compiles()
    {
        var run = Run(Model.Replace(
            "public bool Discontinued { get; set; }",
            "public bool Discontinued { get; set; } public (int A, string B) Pair { get; set; }",
            StringComparison.Ordinal));
        run.Problems.Should().BeEmpty();
        TableEntityBlock(run.Single, "Products").Should().Contain("PropertyEntry<global::Shop.Product, (int A, string B)>(\"Pair\"");
    }

    [Fact]
    public void Obsolete_members_compile_without_warnings()
    {
        var run = Run(Model.Replace(
            "public bool Discontinued { get; set; }",
            "public bool Discontinued { get; set; } [System.Obsolete] public bool Older { get; set; } [System.Obsolete(\"gone\")] public int Old { get; set; } [System.Obsolete(\"gone\", true)] public int Gone { get; set; }",
            StringComparison.Ordinal));
        run.Problems.Should().BeEmpty();
        TableEntityBlock(run.Single, "Products").Should().Contain("\"Old\"").And.Contain("\"Older\"").And.NotContain("\"Gone\"");
    }

    [Fact]
    public void Entity_with_a_protected_constructor_or_required_members_cannot_be_created()
    {
        var run = Run(Model
            .Replace("public class Category\n    {", "public class Category\n    {\n        protected Category() { }", StringComparison.Ordinal)
            .Replace("public string Name { get; set; } = \"\";\n        public double", "public required string Name { get; set; }\n        public double", StringComparison.Ordinal));
        run.Problems.Should().BeEmpty();
        TableEntityBlock(run.Single, "Categories").Should().Contain("null, // Not creatable: the type has no accessible parameterless constructor.");
        TableEntityBlock(run.Single, "Products").Should().Contain("null, // Not creatable: the type has required members.");
    }

    [Fact]
    public void Constructor_that_sets_required_members_can_create()
    {
        var run = Run(Model.Replace(
            "public string Name { get; set; } = \"\";\n        public double",
            "[System.Diagnostics.CodeAnalysis.SetsRequiredMembers] public Product() { Name = \"\"; }\n        public required string Name { get; set; }\n        public double",
            StringComparison.Ordinal));
        run.Problems.Should().BeEmpty();
        TableEntityBlock(run.Single, "Products").Should().Contain("static () => new global::Shop.Product()").And.NotContain("Not creatable");
    }

    [Fact]
    public void Abstract_entity_cannot_be_created()
    {
        var run = Run(Zoo.Replace("public class Animal", "public abstract class Animal", StringComparison.Ordinal));
        run.Problems.Should().BeEmpty();
        TableEntityBlock(run.Single, "Animals").Should().Contain("null, // Not creatable: the type is abstract.");
    }

    [Fact]
    public void Entity_property_added_in_another_tree_updates_the_table()
    {
        const string Entity = "namespace Shop { public class Widget { public int Id { get; set; } } }";
        const string Context = "namespace Shop { [ApiContext] public class WidgetContext : DbContext { public WidgetContext(DbContextOptions<WidgetContext> options) : base(options) { } public DbSet<Widget> Widgets => Set<Widget>(); } }";
        var first = Run(Entity, Context);
        first.Single.Should().NotContain("\"Colour\"");

        var (generated, _) = Rerun(first, 0, text => text.Replace("public int Id { get; set; }", "public int Id { get; set; } public string Colour { get; set; } = \"\";", StringComparison.Ordinal));

        TableEntityBlock(generated.Should().ContainSingle().Subject, "Widgets").Should().Contain("PropertyEntry<global::Shop.Widget, string>(\"Colour\"");
    }

    [Fact]
    public void Add_call_binds_to_the_generated_overload()
    {
        const string Host = " public static class Host { public static void Use(CallerValues<ShopContext> values) => values.Add(new Tenant(1)).Add(new Region(2)); } }";
        var run = Run(Model, "namespace Shop { " + Tenant + " public sealed record Region(int Id); " + Caller("TenantContext", "Tenant") + Caller("RegionContext", "Region", optional: true) + Host);
        run.Problems.Should().BeEmpty();
        AddTargets(run).Should().Equal("Shop.ShopContextApi", "Shop.ShopContextApi");
    }

    [Fact]
    public void Two_contexts_each_get_an_Add_without_ambiguity()
    {
        const string Other = """
            namespace Shop
            {
                [ApiContext]
                public class OtherContext : DbContext
                {
                    public DbSet<Category> Categories => Set<Category>();
                }

                public static class Host
                {
                    public static void Use(CallerValues<ShopContext> shop, CallerValues<OtherContext> other)
                    {
                        shop.Add(new Tenant(1));
                        other.Add(new Tenant(2));
                    }
                }
            }

            """;
        var run = Run(Model, Other, "namespace Shop { " + Tenant + Caller("TenantContext", "Tenant") + " }");
        run.Problems.Should().BeEmpty();
        run.Generated.Should().HaveCount(2);
        AddTargets(run).Should().Equal("Shop.ShopContextApi", "Shop.OtherContextApi");
    }

    [Fact]
    public void ConfigureApi_is_called_from_BuildModel()
    {
        var run = Run(Configured(
            "IConfigureApi<ShopContext>",
            "public static void ConfigureApi(ApiConfiguration<ShopContext> api) => api.NestedOnly(db => db.Products).Hide<Category>(c => c.Products);"));
        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain(ConfigureCall);
        run.Single.IndexOf(ConfigureCall, StringComparison.Ordinal).Should().BeLessThan(run.Single.IndexOf("return builder.Build();", StringComparison.Ordinal));
    }

    [Fact]
    public void Explicit_ConfigureApi_is_called_from_BuildModel()
    {
        var run = Run(Configured(
            "IConfigureApi<ShopContext>",
            "public static bool Configured; static void IConfigureApi<ShopContext>.ConfigureApi(ApiConfiguration<ShopContext> api) { Configured = true; api.NestedOnly(db => db.Products); }"));
        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain(ConfigureCall);

        var assembly = Load(run);
        assembly.GetType("Shop.ShopContextApi", throwOnError: true)!.GetMethod("BuildModel")!.Invoke(null, null).Should().BeOfType<ApiModel>();
        assembly.GetType("Shop.ShopContext", throwOnError: true)!.GetField("Configured")!.GetValue(null).Should().Be(true);
    }

    // The generator registers an inherited navigation on every entity type with a set; hiding it on the declaring type
    // must drop every one of those registrations, and hiding it on a derived type must stop the build.
    [Theory]
    [InlineData("Animal", null)]
    [InlineData("Dog", "*ConfigureApi hides Dog.Owner, which is registered on Animal; hide it as Hide<Animal>*")]
    public void Inherited_navigation_hidden_in_ConfigureApi(string hiddenOn, string? error)
    {
        var run = Run(Zoo
            .Replace("public class Animal { public int Id { get; set; } }", "public class Person { public int Id { get; set; } }\n    public class Animal { public int Id { get; set; } public Person? Owner { get; set; } }", StringComparison.Ordinal)
            .Replace("public class ZooContext : DbContext", "public class ZooContext : DbContext, IConfigureApi<ZooContext>", StringComparison.Ordinal)
            .Replace(
                "public DbSet<Dog> Dogs => Set<Dog>();",
                "public DbSet<Dog> Dogs => Set<Dog>();\n        public DbSet<Person> People => Set<Person>();\n        public static void ConfigureApi(ApiConfiguration<ZooContext> api) => api.Hide<" + hiddenOn + ">(a => a.Owner);",
                StringComparison.Ordinal));
        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("ReferenceEntry<global::Zoo.Animal, global::Zoo.Person>(\"Owner\"")
            .And.Contain("ReferenceEntry<global::Zoo.Dog, global::Zoo.Person>(\"Owner\"");

        var assembly = Load(run);
        var build = () => (ApiModel)assembly.GetType("Zoo.ZooContextApi", throwOnError: true)!.GetMethod("BuildModel")!.Invoke(null, null)!;

        if (error is not null)
        {
            build.Should().Throw<System.Reflection.TargetInvocationException>()
                .WithInnerException<InvalidOperationException>().WithMessage(error);
            return;
        }

        var model = build();
        var findNavigation = typeof(ApiModel).GetMethod("FindNavigation", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        foreach (var type in new[] { "Zoo.Animal", "Zoo.Dog" })
        {
            findNavigation.Invoke(model, [assembly.GetType(type, throwOnError: true), "Owner"]).Should().BeNull(type);
        }
    }

    [Fact]
    public void No_call_for_the_interface_of_another_context()
    {
        var run = Run(
            Configured("IConfigureApi<OtherContext>", "public static void ConfigureApi(ApiConfiguration<OtherContext> api) { }"),
            "namespace Shop { public class OtherContext : DbContext { } }");
        run.Problems.Should().BeEmpty();
        run.Single.Should().NotContain("builder.Configure(");
    }

    // A base class that implements the interface for the context counts; one that implements it for itself does not.
    [Theory]
    [InlineData("ShopContext", true)]
    [InlineData("ConfiguredBase", false)]
    public void Base_class_implementation_counts_only_for_the_context_itself(string target, bool called)
    {
        var run = Run(
            Model.Replace("public class ShopContext : DbContext", "public class ShopContext : ConfiguredBase", StringComparison.Ordinal),
            "namespace Shop { public class ConfiguredBase : DbContext, IConfigureApi<" + target + "> { public ConfiguredBase(DbContextOptions options) : base(options) { } public static void ConfigureApi(ApiConfiguration<" + target + "> api) { } } }");
        run.Problems.Should().BeEmpty();
        if (called)
        {
            run.Single.Should().Contain(ConfigureCall);
        }
        else
        {
            run.Single.Should().NotContain("builder.Configure(");
        }
    }

    [Fact]
    public void No_call_without_the_interface()
    {
        var run = Run(Model.Replace(
            "public DbSet<Product> Products => Set<Product>();",
            "public DbSet<Product> Products => Set<Product>();\n        public static void ConfigureApi(ApiConfiguration<ShopContext> api) => api.NestedOnly(db => db.Products);",
            StringComparison.Ordinal));
        run.Problems.Should().BeEmpty();
        run.Single.Should().NotContain("builder.Configure(");
    }

    // The API-class form
    [Fact]
    public void An_api_class_declares_a_context_of_another_assembly()
    {
        var run = RunWithReferences([BuildData().Reference], InventoryApi);

        run.Problems.Should().BeEmpty();
        run.Driver.GetRunResult().GeneratedTrees.Select(t => Path.GetFileName(t.FilePath)).Where(n => n.EndsWith("Api.g.cs", StringComparison.Ordinal))
            .Should().Equal("Contoso.Api.InventoryContextApi.g.cs");
        run.Single.Should().Contain("namespace Contoso.Api")
            .And.Contain("public static partial class InventoryContextApi")
            .And.Contain("AddInventoryContextApi(this")
            .And.Contain("ValidateInventoryContextApi(this")
            .And.Contain("builder.Sets(Sets());");
        TableEntityBlock(run.Single, "Items").Should().NotBeEmpty();
        TableEntityBlock(run.Single, "Warehouses").Should().NotBeEmpty();
    }

    [Fact]
    public void A_non_public_DbSet_of_a_context_in_another_assembly_is_not_exposed()
    {
        // A compilation imports only the public and protected members of a referenced assembly, and its internal ones
        // only when that assembly grants it InternalsVisibleTo; so the internal Secrets set is not seen.
        var run = RunWithReferences([BuildData().Reference], InventoryApi);

        run.Problems.Should().BeEmpty();
        run.Single.Should().NotContain("\"Secrets\"");
    }

    [Fact]
    public void An_internal_DbSet_is_exposed_when_the_data_assembly_grants_InternalsVisibleTo()
    {
        // The harness compiles the API project as the assembly Sample.
        var data = BuildData("[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"Sample\")]\n" + InventoryData);

        var run = RunWithReferences([data.Reference], InventoryApi);

        run.Problems.Should().BeEmpty();
        TableEntityBlock(run.Single, "Secrets").Should().NotBeEmpty();
    }

    [Fact]
    public void The_names_do_not_change_when_the_attribute_moves()
    {
        var publicData = InventoryData.Replace(InventorySecrets, string.Empty, StringComparison.Ordinal);
        var onContext = Run(publicData.Replace("public class InventoryContext", "[ApiContext] public class InventoryContext", StringComparison.Ordinal));
        var onApiClass = RunWithReferences([BuildData(publicData).Reference], InventoryApi);

        onContext.Problems.Should().BeEmpty();
        onApiClass.Problems.Should().BeEmpty();
        onApiClass.Single.Replace("namespace Contoso.Api\n", string.Empty, StringComparison.Ordinal)
            .Should().Be(onContext.Single.Replace("namespace Contoso.Data\n", string.Empty, StringComparison.Ordinal));
        onApiClass.Single.Should().Contain("static partial class InventoryContextApi")
            .And.Contain("AddInventoryContextApi(this")
            .And.Contain("ValidateInventoryContextApi(this")
            .And.Contain("BuildModel()");
    }

    [Fact]
    public void An_api_class_that_configures_the_api_is_called()
    {
        const System.Reflection.BindingFlags Internal = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var data = BuildData();
        var run = RunWithReferences(
            [data.Reference],
            "namespace Contoso.Api { [ApiContext<Contoso.Data.InventoryContext>] public sealed class InventoryApi : IConfigureApi<Contoso.Data.InventoryContext> { public static void ConfigureApi(ApiConfiguration<Contoso.Data.InventoryContext> api) => api.Hide(db => db.Warehouses); } }");

        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("builder.Configure(static record => global::LittleMonkeyGene.ApiConfiguration.Run<global::Contoso.Data.InventoryContext, global::Contoso.Api.InventoryApi>(record));");
        var model = (ApiModel)Load(run, data).GetType("Contoso.Api.InventoryContextApi", throwOnError: true)!.GetMethod("BuildModel")!.Invoke(null, null)!;
        var findEntity = typeof(ApiModel).GetMethod("FindEntity", Internal, [typeof(string)])!;
        findEntity.Invoke(model, ["Items"]).Should().NotBeNull();
        findEntity.Invoke(model, ["Warehouses"]).Should().BeNull();
    }

    [Fact]
    public void An_internal_api_class_makes_the_generated_classes_internal()
    {
        var run = RunWithReferences([BuildData().Reference], InventoryApi.Replace("public static class", "internal static class", StringComparison.Ordinal));

        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("internal static partial class InventoryContextApi");
    }

    [Fact]
    public void A_context_declared_in_source_by_an_api_class_works_too()
    {
        var run = Run(
            "namespace Shop.Data { public class Thing { public int Id { get; set; } } public class ShopContext : DbContext { public DbSet<Thing> Things => Set<Thing>(); } }",
            "namespace Shop.Api { [ApiContext<Shop.Data.ShopContext>] public static class ShopApi { } }");

        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("namespace Shop.Api").And.Contain("public static partial class ShopContextApi");
        run.Driver.GetRunResult().GeneratedTrees.Should().ContainSingle().Which.FilePath.Should().EndWith("Shop.Api.ShopContextApi.g.cs");
    }

    [Fact]
    public void A_hook_in_the_api_project_is_wired_for_the_declared_context()
    {
        var run = RunWithReferences(
            [BuildData().Reference],
            InventoryApi,
            "namespace Contoso.Api { internal sealed class ItemCheck : IValidate<Contoso.Data.Item> { public ValueTask<HookResult> Validate(Contoso.Data.Item item, WriteContext<Contoso.Data.Item> context) => HookResult.Continue; } }");

        run.Problems.Should().BeEmpty();
        EntityBlock(run.Single, "Items").Should().Contain(".Validate<global::Contoso.Api.ItemCheck>()");
    }

    [Theory]
    [InlineData("namespace Shop { [ApiContext] public class ShopContext : DbContext { public DbSet<Thing> Things => Set<Thing>(); } [ApiContext<ShopContext>] public static class ShopApi { } }")]
    [InlineData("namespace Shop { public class ShopContext : DbContext { public DbSet<Thing> Things => Set<Thing>(); } [ApiContext<ShopContext>] public static class ShopApi { } [ApiContext<ShopContext>] public static class OtherShopApi { } }")]
    public void A_context_declared_twice_gets_no_generated_code(string declarations)
    {
        var run = Run(ThingSource, declarations, ThirdContext);

        GeneratedFiles(run).Should().Equal("Other.Data.ThirdContextApi.g.cs");
    }

    [Fact]
    public void A_context_with_ApiContext_in_its_own_assembly_gets_no_code_from_an_api_class()
    {
        var data = BuildLibrary("Data", generate: true, [], InventoryData.Replace("public class InventoryContext", "[ApiContext] public class InventoryContext", StringComparison.Ordinal));

        var run = RunWithReferences([data.Reference], InventoryApi, ThirdContext);

        GeneratedFiles(run).Should().Equal("Other.Data.ThirdContextApi.g.cs");
    }

    [Theory]
    [InlineData("namespace Shop { public class ShopContext : DbContext { public DbSet<Thing> Things => Set<Thing>(); } [ApiContext<ShopContext>] public static class ShopContextApi { } }")]
    [InlineData("namespace Shop { public class ShopContext : DbContext { public DbSet<Thing> Things => Set<Thing>(); } [ApiContext<ShopContext>] public static class ShopContextOData { } }")]
    [InlineData("namespace A { public class ShopContext : DbContext { public DbSet<Shop.Thing> Things => Set<Shop.Thing>(); } } namespace B { public class ShopContext : DbContext { public DbSet<Shop.Thing> Things => Set<Shop.Thing>(); } } namespace Api { [ApiContext<A.ShopContext>] public static class AApi { } [ApiContext<B.ShopContext>] public static class BApi { } }")]
    public void A_name_clash_gets_no_generated_code(string declarations)
    {
        var run = Run(ThingSource, declarations, ThirdContext);

        GeneratedFiles(run).Should().Equal("Other.Data.ThirdContextApi.g.cs");
    }

    [Fact]
    public void An_api_class_that_is_a_record_gets_no_generated_code()
    {
        var run = RunWithReferences([BuildData().Reference], "namespace Contoso.Api { [ApiContext<Contoso.Data.InventoryContext>] public sealed record InventoryApi; }", ThirdContext);

        run.Problems.Should().BeEmpty();
        GeneratedFiles(run).Should().Equal("Other.Data.ThirdContextApi.g.cs");
    }

    [Fact]
    public void An_api_class_on_a_context_gets_no_generated_code()
    {
        var run = Run(ThingSource, "namespace Shop { [ApiContext<ShopContext>] public class ShopContext : DbContext { public DbSet<Thing> Things => Set<Thing>(); } }", ThirdContext);

        run.Problems.Should().BeEmpty();
        GeneratedFiles(run).Should().Equal("Other.Data.ThirdContextApi.g.cs");
    }

    [Fact]
    public void A_generated_class_named_as_another_declaration_gets_no_generated_code()
    {
        // B's generated BApi would be the API class that declares B2, so only B2 gets code.
        const string Declarations = "namespace Data { [ApiContext] public class B : DbContext { public DbSet<Shop.Thing> Things => Set<Shop.Thing>(); } "
            + "public class B2 : DbContext { public DbSet<Shop.Thing> Things => Set<Shop.Thing>(); } [ApiContext<B2>] public static class BApi { } }";

        var run = Run(ThingSource, Declarations, ThirdContext);

        run.Problems.Should().BeEmpty();
        GeneratedFiles(run).Should().BeEquivalentTo("Data.B2Api.g.cs", "Other.Data.ThirdContextApi.g.cs");
    }

    [Fact]
    public void A_generated_class_named_as_an_existing_class_gets_no_generated_code()
    {
        const string Declarations = "namespace Data { public class A : DbContext { public DbSet<Shop.Thing> Things => Set<Shop.Thing>(); } } "
            + "namespace Api { public class AApi { } [ApiContext<Data.A>] public static class Declaration { } }";

        var run = Run(ThingSource, Declarations, ThirdContext);

        run.Problems.Should().BeEmpty();
        GeneratedFiles(run).Should().Equal("Other.Data.ThirdContextApi.g.cs");
    }

    [Fact]
    public void A_partial_class_that_extends_a_generated_class_leaves_it_generated()
    {
        var run = Run(Model, "namespace Shop { public static partial class ShopContextApi { public static int Extra => 1; } }");

        run.Problems.Should().BeEmpty();
        GeneratedFiles(run).Should().Equal("Shop.ShopContextApi.g.cs");
    }

    [Fact]
    public void Renaming_an_api_class_leaves_the_outputs_cached()
    {
        var first = Run(ThingSource, "namespace Shop { public class ShopContext : DbContext { public DbSet<Thing> Things => Set<Thing>(); } [ApiContext<ShopContext>] public static class ShopApi { } }");
        first.Problems.Should().BeEmpty();

        var (_, reasons) = Rerun(first, 1, text => text.Replace("class ShopApi", "class StoreApi", StringComparison.Ordinal));

        reasons.Should().NotBeEmpty().And.OnlyContain(r => r == IncrementalStepRunReason.Cached || r == IncrementalStepRunReason.Unchanged);
    }

    [Theory]
    [InlineData("string", "CS0311")]
    [InlineData("Missing", "CS0246")]
    public void An_api_class_naming_no_context_gets_no_generated_code(string argument, string error)
    {
        var run = Run("namespace Shop { [ApiContext<" + argument + ">] public static class ShopApi { } }", ThirdContext);

        run.Output.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id)
            .Should().Equal(error);
        run.Driver.GetRunResult().Results.Should().ContainSingle().Which.Exception.Should().BeNull();
        GeneratedFiles(run).Should().Equal("Other.Data.ThirdContextApi.g.cs");
    }

    // Per-context caller contexts
    [Fact]
    public void A_caller_context_without_the_marker_goes_to_every_context()
    {
        var run = Run(Model, Zoo, TenantCaller("ICallerContext<Tenant>"));

        run.Problems.Should().BeEmpty();
        AssertHasTenant(ShopFile(run), "global::Shop.ShopContext");
        AssertHasTenant(ZooFile(run), "global::Zoo.ZooContext");
    }

    [Fact]
    public void A_caller_context_for_one_context_goes_to_that_context_only()
    {
        var run = Run(Model, Zoo, TenantCaller("ICallerContext<Tenant>, IForContext<Shop.ShopContext>"));

        run.Problems.Should().BeEmpty();
        AssertHasTenant(ShopFile(run), "global::Shop.ShopContext");
        AssertHasNoTenant(ZooFile(run), "global::Zoo.ZooContext");
    }

    [Fact]
    public void A_caller_context_for_two_contexts_goes_to_both()
    {
        var run = Run(Model, Zoo, TenantCaller("ICallerContext<Tenant>, IForContext<Shop.ShopContext>, IForContext<Zoo.ZooContext>"));

        run.Problems.Should().BeEmpty();
        AssertHasTenant(ShopFile(run), "global::Shop.ShopContext");
        AssertHasTenant(ZooFile(run), "global::Zoo.ZooContext");
    }

    [Fact]
    public void A_marker_on_an_abstract_base_limits_its_subclasses()
    {
        var run = Run(Model, Zoo, "public abstract class ShopOnly : IForContext<Shop.ShopContext> { }", TenantCaller("ShopOnly, ICallerContext<Tenant>"));

        run.Problems.Should().BeEmpty();
        AssertHasTenant(ShopFile(run), "global::Shop.ShopContext");
        AssertHasNoTenant(ZooFile(run), "global::Zoo.ZooContext");
    }

    [Fact]
    public void A_marker_on_an_interface_limits_its_implementers()
    {
        var run = Run(Model, Zoo, "public interface IShopCallerContext : IForContext<Shop.ShopContext> { }", TenantCaller("ICallerContext<Tenant>, IShopCallerContext"));

        run.Problems.Should().BeEmpty();
        AssertHasTenant(ShopFile(run), "global::Shop.ShopContext");
        AssertHasNoTenant(ZooFile(run), "global::Zoo.ZooContext");
    }

    [Fact]
    public void With_one_context_the_marker_changes_nothing()
    {
        var marked = Run(Model, TenantCaller("ICallerContext<Tenant>, IForContext<Shop.ShopContext>"));
        var unmarked = Run(Model, TenantCaller("ICallerContext<Tenant>"));

        marked.Problems.Should().BeEmpty();
        marked.Single.Should().Be(unmarked.Single);
    }

    [Fact]
    public void A_caller_context_for_a_context_declared_by_an_api_class()
    {
        var run = RunWithReferences([BuildData().Reference], InventoryApi, Zoo, TenantCaller("ICallerContext<Tenant>, IForContext<Contoso.Data.InventoryContext>"));

        run.Problems.Should().BeEmpty();
        AssertHasTenant(run.Generated.Single(g => g.Contains("class InventoryContextApi", StringComparison.Ordinal)), "global::Contoso.Data.InventoryContext");
        AssertHasNoTenant(ZooFile(run), "global::Zoo.ZooContext");
    }

    [Fact]
    public void A_listed_caller_context_for_another_context_is_not_registered()
    {
        var shop = BuildLibrary("ShopData", generate: false, [], ThingSource, "namespace Shop { public class ShopContext : DbContext { public DbSet<Thing> Things => Set<Thing>(); } }");
        var limited = BuildLibrary("Hooks", generate: true, [shop.Reference], TenantCaller("ICallerContext<Tenant>, IForContext<Shop.ShopContext>"));
        var unlimited = BuildLibrary("Hooks", generate: true, [shop.Reference], TenantCaller("ICallerContext<Tenant>"));

        var run = RunWithReferences([shop.Reference, limited.Reference], Zoo);
        var control = RunWithReferences([shop.Reference, unlimited.Reference], Zoo);

        run.Problems.Should().BeEmpty();
        AssertHasNoTenant(WithoutUnusedTenant(run.Single, "global::Zoo.ZooContext"), "global::Zoo.ZooContext");
        AssertHasTenant(control.Single, "global::Zoo.ZooContext");
    }

    [Fact]
    public void A_listed_caller_context_whose_context_is_another_type_here_is_not_registered()
    {
        // The library compiles a linked copy of the context's source; its marker names the library's ShopContext,
        // which is not the referencing project's ShopContext of the same name.
        const string ShopSource = "namespace Shop { public class Thing { public int Id { get; set; } } public class ShopContext : DbContext { public DbSet<Thing> Things => Set<Thing>(); } }";
        var library = BuildLibrary("Hooks", generate: true, [], ShopSource, TenantCaller("ICallerContext<Tenant>, IForContext<Shop.ShopContext>"));

        var run = RunWithReferences([library.Reference], ShopSource.Replace("public class ShopContext", "[ApiContext] public class ShopContext", StringComparison.Ordinal));

        run.Problems.Should().OnlyContain(p => p.Contains("CS0436", StringComparison.Ordinal));
        AssertHasNoTenant(WithoutUnusedTenant(run.Single, "global::Shop.ShopContext"), "global::Shop.ShopContext");
    }

    // Per-context hooks
    [Fact]
    public void A_hook_without_the_marker_is_wired_into_every_context_that_exposes_its_type()
    {
        var run = Run(SharedSupplier, SupplierHook("SupplierCheck", "IValidate<Supplier>"));

        run.Problems.Should().BeEmpty();
        EntityBlock(ShopFile(run), "Suppliers").Should().Contain(".Validate<global::SupplierCheck>()");
        EntityBlock(ZooFile(run), "Suppliers").Should().Contain(".Validate<global::SupplierCheck>()");
        ShopFile(run).Should().Contain("TryAddScoped<global::SupplierCheck>(services);");
        ZooFile(run).Should().Contain("TryAddScoped<global::SupplierCheck>(services);");
    }

    [Fact]
    public void A_hook_for_one_context_is_wired_there_only()
    {
        var run = Run(SharedSupplier, SupplierHook("SupplierAudit", "IAfterUpdate<Supplier>, IForContext<ShopContext>"));

        run.Problems.Should().BeEmpty();
        EntityBlock(ShopFile(run), "Suppliers").Should().Contain(".AfterUpdate<global::SupplierAudit>()");
        ShopFile(run).Should().Contain("TryAddScoped<global::SupplierAudit>(services);");
        ZooFile(run).Should().NotContain("SupplierAudit");
    }

    [Fact]
    public void A_base_type_hook_for_one_context()
    {
        const string Filter = "public sealed class TenantFilter : IFilter<ITenantOwned>, IForContext<ZooContext> { public Expression<Func<ITenantOwned, bool>> Filter(ReadContext context) => e => e.TenantId == 1; }";

        var run = Run(SharedSupplier, Filter);

        run.Problems.Should().BeEmpty();
        EntityBlock(ZooFile(run), "Animals").Should().Contain(".BaseFilter<global::ITenantOwned, global::TenantFilter>()");
        EntityBlock(ZooFile(run), "Suppliers").Should().Contain(".BaseFilter<global::ITenantOwned, global::TenantFilter>()");
        ShopFile(run).Should().NotContain("TenantFilter");
    }

    [Fact]
    public void A_hook_inheriting_the_marker_from_an_abstract_base()
    {
        var run = Run(SharedSupplier, "public abstract class ZooHook : IForContext<ZooContext> { }", SupplierHook("SupplierZooCheck", "ZooHook, IValidate<Supplier>"));

        run.Problems.Should().BeEmpty();
        EntityBlock(ZooFile(run), "Suppliers").Should().Contain(".Validate<global::SupplierZooCheck>()");
        ShopFile(run).Should().NotContain("SupplierZooCheck");
    }

    [Fact]
    public void A_query_source_per_context_for_a_shared_type()
    {
        const string Sources = """
            public sealed class ShopSuppliers : IQuerySource<Supplier>, IForContext<ShopContext> { public System.Linq.IQueryable<Supplier> Source(ReadContext context) => context.DbContext.Set<Supplier>(); }
            public sealed class ZooSuppliers : IQuerySource<Supplier>, IForContext<ZooContext> { public System.Linq.IQueryable<Supplier> Source(ReadContext context) => context.DbContext.Set<Supplier>(); }
            """;

        var run = Run(SharedSupplier, Sources);

        run.Problems.Should().BeEmpty();
        EntityBlock(ShopFile(run), "Suppliers").Should().Contain(".Source<global::ShopSuppliers>()").And.NotContain("ZooSuppliers");
        EntityBlock(ZooFile(run), "Suppliers").Should().Contain(".Source<global::ZooSuppliers>()").And.NotContain("ShopSuppliers");
        ShopFile(run).Should().NotContain("ZooSuppliers");
        ZooFile(run).Should().NotContain("ShopSuppliers");
    }

    [Fact]
    public void With_one_context_the_marker_changes_nothing_for_a_hook()
    {
        const string Hook = "public sealed class ProductCheck : IValidate<Shop.Product>{0} { public ValueTask<HookResult> Validate(Shop.Product item, WriteContext<Shop.Product> context) => HookResult.Continue; }";

        var marked = Run(Model, Hook.Replace("{0}", ", IForContext<Shop.ShopContext>", StringComparison.Ordinal));
        var unmarked = Run(Model, Hook.Replace("{0}", string.Empty, StringComparison.Ordinal));

        marked.Problems.Should().BeEmpty();
        unmarked.Single.Should().Contain(".Validate<global::ProductCheck>()");
        marked.Single.Should().Be(unmarked.Single);
    }

    /// <summary>
    /// Lists, in source order, the classes declaring the methods that the <c>Add</c> calls in the test's own source bind to.
    /// </summary>
    private static string[] AddTargets(GeneratorRun run)
    {
        var compilation = run.Output;
        return
        [
            .. compilation.SyntaxTrees
                .Where(t => !t.FilePath.EndsWith(".g.cs", StringComparison.Ordinal))
                .SelectMany(t => t.GetRoot(TestContext.Current.CancellationToken)
                    .DescendantNodes()
                    .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>()
                    .Where(i => i.Expression is Microsoft.CodeAnalysis.CSharp.Syntax.MemberAccessExpressionSyntax { Name.Identifier.Text: "Add" })
                    .Select(i => compilation.GetSemanticModel(t).GetSymbolInfo(i, TestContext.Current.CancellationToken).Symbol!.ContainingType.ToDisplayString())),
        ];
    }

    /// <summary>
    /// Builds the data model of the API-class tests as a library of its own, without generated code.
    /// </summary>
    private static Library BuildData(string source = InventoryData)
        => BuildLibrary("Data", generate: false, [], source);

    /// <summary>
    /// Lists the file names of the generated API classes of a run.
    /// </summary>
    private static string[] GeneratedFiles(GeneratorRun run)
        => [.. run.Driver.GetRunResult().GeneratedTrees.Select(t => Path.GetFileName(t.FilePath)).Where(n => n.EndsWith("Api.g.cs", StringComparison.Ordinal))];

    private static string NestedInInternalClass(string model)
    {
        const string Start = "    [ApiContext]\n    public class ShopContext";
        const string End = "public DbSet<Product> Products => Set<Product>();\n    }\n";
        model.Should().Contain(Start).And.Contain(End);
        return model
            .Replace(Start, "    internal static class Outer {\n    [ApiContext]\n    public class ShopContext", StringComparison.Ordinal)
            .Replace(End, End + "    }\n", StringComparison.Ordinal);
    }

    private static string Configured(string configureInterface, string member)
        => Model
            .Replace("public class ShopContext : DbContext", "public class ShopContext : DbContext, " + configureInterface, StringComparison.Ordinal)
            .Replace("public DbSet<Product> Products => Set<Product>();", "public DbSet<Product> Products => Set<Product>();\n        " + member, StringComparison.Ordinal);

    private static string TenantCaller(string bases)
        => "public sealed record Tenant(int Id); public sealed class TenantContext : " + bases + " { public ValueTask Apply(Tenant value, System.Threading.CancellationToken cancellationToken) => default; }";

    /// <summary>
    /// Writes a hook class of <see cref="GeneratorHarness.SharedSupplier"/>'s <c>Supplier</c> with the given bases and
    /// the members of <c>IValidate</c> and <c>IAfterUpdate</c>.
    /// </summary>
    private static string SupplierHook(string name, string bases)
        => "public sealed class " + name + " : " + bases + " { public ValueTask<HookResult> Validate(Supplier item, WriteContext<Supplier> context) => HookResult.Continue; public ValueTask<HookResult> AfterUpdate(Supplier item, WriteContext<Supplier> context) => HookResult.Continue; }";

    private static string ShopFile(GeneratorRun run)
        => run.Generated.Single(g => g.Contains("class ShopContextApi", StringComparison.Ordinal));

    private static string ZooFile(GeneratorRun run)
        => run.Generated.Single(g => g.Contains("class ZooContextApi", StringComparison.Ordinal));

    /// <summary>
    /// Asserts that a context's generated file registers the caller context class of <see cref="TenantCaller"/> and
    /// writes its typed overloads.
    /// </summary>
    private static void AssertHasTenant(string generated, string context)
        => generated.Should().Contain("builder.CallerContext<global::Tenant, global::TenantContext>();")
            .And.Contain("TryAddScoped<global::TenantContext>(services);")
            .And.Contain("For(this global::LittleMonkeyGene.ApiCaller<" + context + "> caller, global::Tenant value)")
            .And.Contain("Add(this global::LittleMonkeyGene.CallerValues<" + context + "> values, global::Tenant value)");

    /// <summary>
    /// Asserts that a context's generated file names neither the caller context class of <see cref="TenantCaller"/>
    /// nor its value type.
    /// </summary>
    private static void AssertHasNoTenant(string generated, string context)
        => generated.Should().NotContain("TenantContext")
            .And.NotContain("global::Tenant")
            .And.NotContain("Add(this global::LittleMonkeyGene.CallerValues<" + context + "> values, global::Tenant value)");

    /// <summary>
    /// Asserts that a context's generated file notes the listed caller context class of <see cref="TenantCaller"/> for
    /// the startup log once, and returns the file without that line.
    /// </summary>
    private static string WithoutUnusedTenant(string generated, string context)
    {
        var line = "builder.UnusedReferencedCallerContext(\"TenantContext\", \"Hooks\", nameof(" + context + "));";
        Regex.Count(generated, Regex.Escape(line)).Should().Be(1);
        return generated.Replace(line, string.Empty, StringComparison.Ordinal);
    }

    private static string Caller(string name, string value, string access = "public", bool optional = false)
        => (optional ? "[OptionalCallerContext] " : string.Empty) + access + " sealed class " + name + " : ICallerContext<" + value + "> { public ValueTask Apply(" + value + " value, System.Threading.CancellationToken cancellationToken) => default; }";

    [GeneratedRegex(@"TryAddScoped<global::Shop\.Both>")]
    private static partial Regex BothRegistration();

    /// <summary>
    /// Loads the generated code of a run, registers its API and checks that the model has every set of the entity
    /// table under the same name, and can follow every navigation the table lists.
    /// </summary>
    private static void TableAndModelAgree(GeneratorRun run, string contextName)
    {
        const System.Reflection.BindingFlags Internal = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        run.Problems.Should().BeEmpty();
        var assembly = Load(run);
        var context = assembly.GetType(contextName, throwOnError: true)!;
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        assembly.GetType(contextName + "Api", throwOnError: true)!.GetMethod("Add" + context.Name + "Api")!.Invoke(null, [services]);
        using var provider = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);
        var contextModelType = typeof(ContextModel<>).MakeGenericType(context);
        var model = (ApiModel)contextModelType.GetProperty("Model", Internal)!.GetValue(provider.GetService(contextModelType))!;
        var tableType = typeof(EntityTable<>).MakeGenericType(context);
        var table = provider.GetService(tableType)!;
        var sets = (IReadOnlyList<EntitySetEntry>)tableType.GetProperty("Sets", Internal)!.GetValue(table)!;
        var findEntity = typeof(ApiModel).GetMethod("FindEntity", Internal, [typeof(Type)])!;
        var canNavigate = typeof(ApiModel).GetMethod("CanNavigate", Internal)!;

        sets.Should().NotBeEmpty();
        var navigations = 0;
        foreach (var set in sets)
        {
            var binding = findEntity.Invoke(model, [set.ClrType]);
            binding.Should().NotBeNull(set.Name);
            binding!.GetType().GetProperty("SetName", Internal)!.GetValue(binding).Should().Be(set.Name);
            foreach (var navigation in (System.Collections.IEnumerable)set.GetType().GetProperty("Navigations")!.GetValue(set)!)
            {
                var kind = navigation.GetType().GetGenericTypeDefinition();
                var name = (string)navigation.GetType().GetProperty("Name")!.GetValue(navigation)!;
                var target = navigation.GetType().GetGenericArguments()[1];
                canNavigate.Invoke(model, [set.ClrType, name, target, kind == typeof(CollectionEntry<,>)]).Should().Be(true, $"{set.Name}.{name}");
                navigations++;
            }
        }

        navigations.Should().BePositive();
    }
}
