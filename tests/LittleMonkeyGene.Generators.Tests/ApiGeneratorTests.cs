using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using static LittleMonkeyGene.Generators.Tests.GeneratorHarness;

namespace LittleMonkeyGene.Generators.Tests;

public class ApiGeneratorTests
{
    private const string Filter = "public Expression<Func<Product, bool>> Filter(ReadContext context) => p => true;";
    private const string AsyncFilter = "public ValueTask<Expression<Func<Product, bool>>> FilterAsync(ReadContext context) => new(p => true);";
    private const string Scope = "public static void Scope(FilterScope<Product> scope) => scope.AtRoot();";

    [Fact]
    public void Output_compiles()
    {
        var run = Run(Model);
        Assert.Empty(run.Problems);
        Assert.Contains("class ShopContextApi", run.Single);
    }

    [Fact]
    public void No_context_no_output()
        => Assert.Empty(Run(Model.Replace("[ApiContext]", string.Empty)).Generated);

    [Fact]
    public void Entities_and_navigations_are_emitted()
    {
        var text = Run(Model).Single;
        Assert.Contains("Entity<global::Shop.Category>(\"Categories\"", text);
        Assert.Contains("Entity<global::Shop.Product>(\"Products\"", text);
        Assert.Contains("Collection<global::Shop.Category, global::Shop.Product>(\"Products\"", text);
        Assert.Contains("Reference<global::Shop.Product, global::Shop.Category>(\"Category\"", text);
    }

    [Fact]
    public void Direct_filter_is_emitted()
    {
        var run = Run(Model, "namespace Shop { public class F : IFilter<Product> { " + Filter + " } }");
        Assert.Empty(run.Problems);
        Assert.Contains(".Filter<global::Shop.F>()", EntityBlock(run.Single, "Products"));
        Assert.DoesNotContain("global::Shop.F>", EntityBlock(run.Single, "Categories"));
    }

    [Fact]
    public void Scoped_filter_is_emitted()
        => Assert.Contains(
            ".ScopedFilter<global::Shop.ActiveOnlyFilter>()",
            EntityBlock(Run(Model).Single, "Products"));

    [Fact]
    public void Async_and_scoped_async_are_emitted()
    {
        var run = Run(
            Model,
            "namespace Shop { public class A1 : IAsyncFilter<Product> { " + AsyncFilter + " } public class A2 : IAsyncFilter<Product>, IScoped<Product> { " + Scope + AsyncFilter + " } }");
        Assert.Empty(run.Problems);
        var block = EntityBlock(run.Single, "Products");
        Assert.Contains(".AsyncFilter<global::Shop.A1>()", block);
        Assert.Contains(".ScopedAsyncFilter<global::Shop.A2>()", block);
    }

    [Fact]
    public void Base_filter_is_emitted_per_matching_entity()
    {
        var text = Run(Model).Single;
        Assert.Contains(
            ".BaseFilter<global::Shop.ITenantOwned, global::Shop.TenantFilter>()",
            EntityBlock(text, "Products"));
        Assert.DoesNotContain("TenantFilter", EntityBlock(text, "Categories"));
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
        Assert.Empty(run.Problems);
        var block = EntityBlock(run.Single, "Products");
        Assert.Contains(".Authorize<global::Shop.H1>()", block);
        Assert.Contains(".BeforeInsert<global::Shop.H2>()", block);
        Assert.Contains(".Validate<global::Shop.H3>()", block);
        Assert.Contains(".AroundInsert<global::Shop.H4>()", block);
        Assert.Contains(".AfterInsert<global::Shop.H5>()", block);
        Assert.Contains(".AfterInsertCommitted<global::Shop.H6>()", block);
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
        Assert.Empty(run.Problems);
        Assert.Contains(".BeforeInsert<global::Shop.Early>(order: -10)", EntityBlock(run.Single, "Products"));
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
        Assert.Empty(run.Problems);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(run.Single, "TryAddScoped<global::Shop\\.Both>"));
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
        Assert.Empty(run.Problems);
        Assert.Contains("TryAddScoped<global::GlobalHook>", run.Single);
        Assert.Contains("TryAddScoped<global::Shop.InternalHook>", run.Single);
        Assert.Contains("TryAddScoped<global::Shop.Outer.NestedHook>", run.Single);
    }

    [Fact]
    public void Explicitly_implemented_scope_compiles()
    {
        var run = Run(Model, "namespace Shop { public class E : IFilter<Product>, IScoped<Product> { static void IScoped<Product>.Scope(FilterScope<Product> scope) => scope.AtRoot(); " + Filter + " } }");
        Assert.Empty(run.Problems);
        Assert.Contains(".ScopedFilter<global::Shop.E>()", EntityBlock(run.Single, "Products"));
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
        Assert.Empty(run.Problems);
        Assert.Contains(".Filter<global::Shop.Two>()", EntityBlock(run.Single, "Products"));
        Assert.Contains(".Filter<global::Shop.Two>()", EntityBlock(run.Single, "Categories"));
    }

    [Fact]
    public void Collection_shapes_are_recognised()
    {
        var run = Run(Model.Replace(
            "public List<Product> Products { get; set; } = new();",
            "public List<Product> Products { get; set; } = new(); public ICollection<Product> More { get; set; } = new List<Product>(); public IReadOnlyCollection<Product> Fixed { get; set; } = new List<Product>(); public string[] Tags { get; set; } = Array.Empty<string>();"));
        Assert.Empty(run.Problems);
        Assert.Contains("Collection<global::Shop.Category, global::Shop.Product>(\"More\"", run.Single);
        Assert.Contains("Collection<global::Shop.Category, global::Shop.Product>(\"Fixed\"", run.Single);
        Assert.DoesNotContain("\"Tags\"", run.Single);
    }

    [Fact]
    public void Abstract_and_generic_hooks_are_skipped()
    {
        var run = Run(Model, "namespace Shop { public abstract class AbstractHook : IFilter<Product> { " + Filter + " } public class GenericHook<T> : IFilter<Product> { " + Filter + " } }");
        Assert.Empty(run.Problems);
        Assert.DoesNotContain("AbstractHook", run.Single);
        Assert.DoesNotContain("GenericHook", run.Single);
    }

    [Fact]
    public void Record_hook_is_wired()
    {
        var run = Run(Model, "namespace Shop { public sealed record R(ICurrentTenant Tenant) : IFilter<Product> { " + Filter + " } }");
        Assert.Empty(run.Problems);
        Assert.Contains(".Filter<global::Shop.R>()", EntityBlock(run.Single, "Products"));
        Assert.Contains("TryAddScoped<global::Shop.R>", run.Single);
    }

    [Fact]
    public void Keyword_navigation_name_compiles()
    {
        var run = Run(Model.Replace(
            "public List<Product> Products { get; set; } = new();",
            "public List<Product> Products { get; set; } = new(); public List<Product> @event { get; set; } = new();"));
        Assert.Empty(run.Problems);
        Assert.Contains("(\"event\", static parent => parent.@event", run.Single);
    }

    [Fact]
    public void Nullable_navigations_compile()
    {
        var run = Run(Model.Replace(
            "public List<Product> Products { get; set; } = new();",
            "public List<Product> Products { get; set; } = new(); public List<Product>? Maybe { get; set; } public ICollection<Product?> Holes { get; set; } = new List<Product?>();")
            .Replace("public Category Category { get; set; } = null!;", "public Category? Category { get; set; }"));
        Assert.Empty(run.Problems);
        Assert.Contains("\"Maybe\"", run.Single);
        Assert.Contains("\"Holes\"", run.Single);
        Assert.Contains("Reference<global::Shop.Product, global::Shop.Category>(\"Category\"", run.Single);
    }

    [Fact]
    public void Generic_context_produces_no_output()
    {
        var run = Run("namespace Shop { public class Thing { public int Id { get; set; } } [ApiContext] public class Db<T> : DbContext { public DbSet<Thing> Things => Set<Thing>(); } }");
        Assert.Empty(run.Problems);
        Assert.Empty(run.Generated);
    }

    [Fact]
    public void Same_named_contexts_in_two_namespaces_both_generate()
    {
        var run = Run(
            "namespace One { public class Thing { public int Id { get; set; } } [ApiContext] public class Db : DbContext { public DbSet<Thing> Things => Set<Thing>(); } }",
            "namespace Two { public class Thing { public int Id { get; set; } } [ApiContext] public class Db : DbContext { public DbSet<Thing> Things => Set<Thing>(); } }");
        Assert.Empty(run.Problems);
        Assert.Equal(2, run.Generated.Count);
    }

    [Fact]
    public void File_local_hook_is_skipped()
    {
        var run = Run(Model, "namespace Shop { file class FileHook : IFilter<Product> { " + Filter + " } }");
        Assert.Empty(run.Problems);
        Assert.DoesNotContain("FileHook", run.Single);
    }

    [Fact]
    public void Edit_to_a_hook_body_does_not_rerun_emission()
    {
        var first = Run(Model);
        var tree = first.Output.SyntaxTrees.First();
        var text = tree.GetText(TestContext.Current.CancellationToken).ToString().Replace("p => !p.Discontinued", "p => p.Discontinued == false");
        var edited = first.Output
            .RemoveSyntaxTrees(first.Output.SyntaxTrees.Skip(1))
            .ReplaceSyntaxTree(tree, CSharpSyntaxTree.ParseText(text, cancellationToken: TestContext.Current.CancellationToken));
        var second = first.Driver.RunGenerators(edited, TestContext.Current.CancellationToken).GetRunResult();
        var reasons = second.Results.Single().TrackedOutputSteps
            .SelectMany(step => step.Value)
            .SelectMany(step => step.Outputs)
            .Select(output => output.Reason)
            .ToArray();
        Assert.NotEmpty(reasons);
        Assert.All(reasons, reason => Assert.True(
            reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged,
            $"Output step was {reason}"));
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
        Assert.Empty(run.Problems);
        var animals = EntityBlock(run.Single, "Animals");
        Assert.Contains(".DerivedFilter<global::Zoo.Dog, global::Zoo.DogFilter>()", animals);
        Assert.Contains(".DerivedAsyncFilter<global::Zoo.Dog, global::Zoo.DogFilterAsync>()", animals);
        Assert.Contains(".Filter<global::Zoo.DogFilter>()", EntityBlock(run.Single, "Dogs"));
    }

    [Fact]
    public void Output_is_deterministic()
    {
        var hooks = "namespace Shop { public class Zed : IFilter<Product> { " + Filter + " } public class Abe : IFilter<Product> { " + Filter + " } }";
        var text = Run(Model, hooks).Single;
        Assert.True(text.IndexOf("Filter<global::Shop.Abe>", StringComparison.Ordinal) < text.IndexOf("Filter<global::Shop.Zed>", StringComparison.Ordinal));
        Assert.True(text.IndexOf("\"Categories\"", StringComparison.Ordinal) < text.IndexOf("\"Products\"", StringComparison.Ordinal));
    }

    [Fact]
    public void Unrelated_edit_does_not_rerun_emission()
    {
        var first = Run(Model);
        var edited = first.Output
            .RemoveSyntaxTrees(first.Output.SyntaxTrees.Skip(1))
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText("class Unrelated { }", cancellationToken: TestContext.Current.CancellationToken));
        var second = first.Driver.RunGenerators(edited, TestContext.Current.CancellationToken).GetRunResult();
        var reasons = second.Results.Single().TrackedOutputSteps
            .SelectMany(step => step.Value)
            .SelectMany(step => step.Outputs)
            .Select(output => output.Reason)
            .ToArray();
        Assert.NotEmpty(reasons);
        Assert.All(reasons, reason => Assert.True(
            reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged,
            $"Output step was {reason}"));
    }
}
