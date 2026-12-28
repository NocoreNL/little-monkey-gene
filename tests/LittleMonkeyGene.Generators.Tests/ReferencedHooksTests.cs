using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using static LittleMonkeyGene.Generators.Tests.GeneratorHarness;

namespace LittleMonkeyGene.Generators.Tests;

/// <summary>
/// The context's project registers the hook and caller context classes that referenced assemblies list in their
/// <c>LittleMonkeyGeneHooks</c> attribute, exactly as it registers its own.
/// </summary>
public class ReferencedHooksTests
{
    // The entities and the hooks live in a library without a marked context; the context's project only declares the
    // context.
    private const string Entities = """
        namespace Shop
        {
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
                public bool Discontinued { get; set; }
                public int TenantId { get; set; }
                public int CategoryId { get; set; }
                public Category Category { get; set; } = null!;
            }
        }

        """;

    private const string Hooks = """
        namespace Shop
        {
            public sealed class ActiveOnlyFilter : IFilter<Product>
            {
                public Expression<Func<Product, bool>> Filter(ReadContext context) => p => !p.Discontinued;
            }

            public sealed class TenantOneFilter : IFilter<ITenantOwned>
            {
                public Expression<Func<ITenantOwned, bool>> Filter(ReadContext context) => e => e.TenantId == 1;
            }

            [HookOrder(-10)]
            public sealed class Stamp : IBeforeInsert<Product>
            {
                public ValueTask<HookResult> BeforeInsert(Product item, WriteContext<Product> context) => HookResult.Continue;
            }

            public sealed class TenantStamp : IBeforeInsert<ITenantOwned>
            {
                public ValueTask<HookResult> BeforeInsert(ITenantOwned item, WriteContext<ITenantOwned> context) => HookResult.Continue;
            }

            // Not an entity of ShopContext: the hook matches nothing there, which the startup check logs.
            public sealed class Supplier
            {
                public int Id { get; set; }
            }

            public sealed class SupplierFilter : IFilter<Supplier>
            {
                public Expression<Func<Supplier, bool>> Filter(ReadContext context) => s => s.Id > 0;
            }

            public sealed record Tenant(int Id);

            public sealed class TenantContext : ICallerContext<Tenant>
            {
                public ValueTask Apply(Tenant value, System.Threading.CancellationToken cancellationToken) => default;
            }
        }

        """;

    // An authorizer on the zoo libraries' Mammal, which lies between the entities Animal and Dog.
    private const string MammalGate = "public sealed class MammalGate : IAuthorize<Mammal> { public ValueTask<HookResult> Authorize(AuthorizeContext context) => HookResult.Continue; }";

    private const string Context = """
        namespace Shop
        {
            [ApiContext]
            public class ShopContext : DbContext
            {
                public ShopContext(DbContextOptions<ShopContext> options) : base(options) { }
                public DbSet<Category> Categories => Set<Category>();
                public DbSet<Product> Products => Set<Product>();
            }
        }

        """;

    // The only context of a project that references LimitedData and LimitedHooks.
    private const string LimitedZoo = "[ApiContext] public class ZooContext : DbContext { public ZooContext(DbContextOptions<ZooContext> options) : base(options) { } public DbSet<Supplier> Suppliers => Set<Supplier>(); }";

    // ShopContext, declared here, and SharedData's ZooContext, declared by an API class; both expose SharedData's Supplier.
    private const string SharedContexts = "[ApiContext] public class ShopContext : DbContext { public ShopContext(DbContextOptions<ShopContext> options) : base(options) { } public DbSet<Supplier> Suppliers => Set<Supplier>(); } "
        + "[ApiContext<ZooContext>] public static class ZooApi { }";

    private const string LocalFilter = """
        namespace Shop
        {
            public sealed class ZLocalFilter : IFilter<Product>
            {
                public Expression<Func<Product, bool>> Filter(ReadContext context) => p => p.Id > 0;
            }
        }

        """;

    [Fact]
    public void Referenced_filter_is_registered()
    {
        var run = RunWithReferences([HooksLibrary().Reference], Context, LocalFilter);

        run.Problems.Should().BeEmpty();
        Diagnostics(run).Should().BeEmpty();
        var text = run.Single;
        Regex.Count(text, Regex.Escape("TryAddScoped<global::Shop.ActiveOnlyFilter>(services);")).Should().Be(1);
        Regex.Count(text, Regex.Escape("TryAddScoped<global::Shop.Stamp>(services);")).Should().Be(1);
        var block = EntityBlock(text, "Products");
        block.Should().Contain(".Filter<global::Shop.ActiveOnlyFilter>()");
        block.Should().Contain(".BeforeInsert<global::Shop.Stamp>(order: -10)");

        // Referenced hooks come after local ones, although ActiveOnlyFilter sorts before ZLocalFilter.
        block.IndexOf(".Filter<global::Shop.ZLocalFilter>()", StringComparison.Ordinal)
            .Should().BeGreaterThan(0).And.BeLessThan(block.IndexOf(".Filter<global::Shop.ActiveOnlyFilter>()", StringComparison.Ordinal));
        EntityBlockOrEmpty(text, "Categories").Should().NotContain("ActiveOnlyFilter");
    }

    [Fact]
    public void Startup_log_names_a_hook_without_any_global_qualifier()
    {
        // The startup log (event 6) names a hook as a person reads it, inside type arguments too.
        SourceText.WithoutGlobal("global::Shop.Filter<global::Shop.Supplier, global::System.Collections.Generic.List<global::Shop.Tag>>")
            .Should().Be("Shop.Filter<Shop.Supplier, System.Collections.Generic.List<Shop.Tag>>");
    }

    [Fact]
    public void Referenced_base_type_step_is_registered()
    {
        var run = RunWithReferences([HooksLibrary().Reference], Context);

        run.Problems.Should().BeEmpty();
        var block = EntityBlock(run.Single, "Products");
        block.Should().Contain(".BaseFilter<global::Shop.ITenantOwned, global::Shop.TenantOneFilter>()");
        block.Should().Contain(".BaseBeforeInsert<global::Shop.ITenantOwned, global::Shop.TenantStamp>()");
        EntityBlockOrEmpty(run.Single, "Categories").Should().NotContain("Tenant");
        run.Single.Should().Contain("TryAddScoped<global::Shop.TenantOneFilter>(services);")
            .And.Contain("TryAddScoped<global::Shop.TenantStamp>(services);");
    }

    [Fact]
    public void Referenced_caller_context_is_registered()
    {
        var run = RunWithReferences([HooksLibrary().Reference], Context);

        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("TryAddScoped<global::Shop.TenantContext>(services);")
            .And.Contain("builder.CallerContext<global::Shop.Tenant, global::Shop.TenantContext>();")
            .And.Contain("public static global::LittleMonkeyGene.ApiCaller<global::Shop.ShopContext> For(this global::LittleMonkeyGene.ApiCaller<global::Shop.ShopContext> caller, global::Shop.Tenant value)");
    }

    [Fact]
    public void Unmatched_referenced_hook_is_noted_for_the_startup_log()
    {
        var run = RunWithReferences([HooksLibrary().Reference], Context);

        run.Problems.Should().BeEmpty();
        Diagnostics(run).Should().BeEmpty();
        var text = run.Single;
        Regex.Count(text, Regex.Escape("builder.UnusedReferencedHook(\"Shop.SupplierFilter\", \"Hooks\", nameof(global::Shop.ShopContext));"))
            .Should().Be(1);
        text.Should().NotContain("TryAddScoped<global::Shop.SupplierFilter>");

        // A matched hook, and a caller context class, are used and so not noted.
        Regex.Count(text, Regex.Escape("builder.UnusedReferencedHook(")).Should().Be(1);
    }

    [Fact]
    public void Referenced_hook_matched_through_a_base_type_is_not_noted_as_unused()
    {
        // Neither hook names an entity type: one is written for a base class of the entities, the other for an
        // interface the product implements only through another interface.
        const string Indirect = """
            namespace Shop
            {
                public interface IKeyed { int Id { get; } }

                public interface ITenantOwned : IKeyed { int TenantId { get; } }

                public abstract class Entity { public int Id { get; set; } }

                public class Category : Entity
                {
                    public string Name { get; set; } = "";
                    public List<Product> Products { get; set; } = new();
                }

                public class Product : Entity, ITenantOwned
                {
                    public int TenantId { get; set; }
                    public int CategoryId { get; set; }
                    public Category Category { get; set; } = null!;
                }

                public sealed class EntityFilter : IFilter<Entity>
                {
                    public Expression<Func<Entity, bool>> Filter(ReadContext context) => e => e.Id > 0;
                }

                public sealed class KeyedStamp : IBeforeInsert<IKeyed>
                {
                    public ValueTask<HookResult> BeforeInsert(IKeyed item, WriteContext<IKeyed> context) => HookResult.Continue;
                }
            }

            """;
        var library = BuildLibrary("Indirect", generate: true, [], Indirect);

        var run = RunWithReferences([library.Reference], Context);

        run.Problems.Should().BeEmpty();
        Diagnostics(run).Should().BeEmpty();
        var text = run.Single;
        EntityBlock(text, "Products").Should().Contain(".BaseFilter<global::Shop.Entity, global::Shop.EntityFilter>()")
            .And.Contain(".BaseBeforeInsert<global::Shop.IKeyed, global::Shop.KeyedStamp>()");
        EntityBlock(text, "Categories").Should().Contain(".BaseFilter<global::Shop.Entity, global::Shop.EntityFilter>()")
            .And.NotContain("KeyedStamp");
        text.Should().NotContain("builder.UnusedReferencedHook(");
    }

    [Fact]
    public void Duplicate_listing_registers_once()
    {
        // The library's filter is also compiled into the context's project, as through a linked file; C# then names
        // the local class (CS0436), and the generator registers it once.
        const string Linked = """
            namespace Shop
            {
                public sealed class ActiveOnlyFilter : IFilter<Product>
                {
                    public Expression<Func<Product, bool>> Filter(ReadContext context) => p => !p.Discontinued;
                }
            }

            """;

        var run = RunWithReferences([HooksLibrary().Reference], Context, Linked);

        run.Problems.Should().NotBeEmpty().And.OnlyContain(p => p.Contains("CS0436", StringComparison.Ordinal));
        Diagnostics(run).Should().BeEmpty();
        var text = run.Single;
        Regex.Count(text, Regex.Escape("TryAddScoped<global::Shop.ActiveOnlyFilter>(services);")).Should().Be(1);
        Regex.Count(EntityBlock(text, "Products"), Regex.Escape(".Filter<global::Shop.ActiveOnlyFilter>()")).Should().Be(1);
    }

    [Fact]
    public void Class_listed_by_two_assemblies_registers_once()
    {
        // A second library that lists the first library's filter as well, as a hand-written or merged listing would.
        var hooks = HooksLibrary();
        var other = BuildLibrary(
            "Other",
            generate: false,
            [hooks.Reference],
            "[assembly: LittleMonkeyGene.LittleMonkeyGeneHooks(typeof(Shop.ActiveOnlyFilter))]");

        var run = RunWithReferences([hooks.Reference, other.Reference], Context);

        run.Problems.Should().BeEmpty();
        Diagnostics(run).Should().BeEmpty();
        var text = run.Single;
        Regex.Count(text, Regex.Escape("TryAddScoped<global::Shop.ActiveOnlyFilter>(services);")).Should().Be(1);
        Regex.Count(EntityBlock(text, "Products"), Regex.Escape(".Filter<global::Shop.ActiveOnlyFilter>()")).Should().Be(1);
    }

    [Fact]
    public async Task Authorizer_on_a_linked_copy_of_an_operation_is_not_registered_and_reports_LMG039()
    {
        // The hook library compiles the context project's operation through a linked file, so that it can write
        // IAuthorize<Discontinue>: its Discontinue is another type than the context project's. Registering the
        // authorizer on the operation would not compile (CS0311); its authorizer for the shared entity still counts.
        var (references, sources) = Scenario("LMG039");

        var run = RunWithReferences(references.Select(static r => r.Reference), sources);
        var diagnostics = await Analyze(references, sources);

        run.Problems.Should().NotBeEmpty().And.OnlyContain(p => p.Contains("CS0436", StringComparison.Ordinal));
        Diagnostics(run).Should().BeEmpty();
        run.Single.Should().Contain("TryAddScoped<global::Shop.Gate>(services);")
            .And.Contain("builder.BoundAction<global::Shop.Discontinue, global::Shop.Product, global::LittleMonkeyGene.NoArgs, global::Shop.Product>(\"Discontinue\", static op => op.ResultCheckedAtCompileTime());");
        EntityBlock(run.Single, "Products").Should().Contain(".Authorize<global::Shop.Gate>()");
        var diagnostic = diagnostics.Should().ContainSingle().Subject;
        diagnostic.Id.Should().Be("LMG039");
        diagnostic.Severity.Should().Be(DiagnosticSeverity.Warning);
        diagnostic.Location.Should().Be(Location.None);
        Message(diagnostic).Should().Be(
            "'Shop.Gate' in assembly 'LinkedHooks' names 'Shop.Discontinue' of assembly 'LinkedHooks', but 'Shop.Discontinue' names another type in this project, as when a source file is linked into both projects; nothing 'Shop.Gate' declares for 'Shop.Discontinue' is registered; declare 'Shop.Discontinue' in one project and reference it from the other");
    }

    [Fact]
    public async Task Hooks_on_a_linked_copy_of_an_entity_are_not_registered_and_report_LMG039()
    {
        // The entity is declared in the context's project and linked into the hook library: a hook that names only the
        // library's copy is not registered at all, and a filter on a type derived from the copy is not wired through it.
        const string Product = "namespace Shop { public class Product { public int Id { get; set; } public bool Discontinued { get; set; } } }";
        var library = BuildLibrary(
            "LinkedHooks",
            generate: true,
            [],
            Product,
            """
            namespace Shop
            {
                public sealed class Gate : IAuthorize<Product>
                {
                    public ValueTask<HookResult> Authorize(AuthorizeContext context) => HookResult.Continue;
                }

                public class Special : Product { }

                public sealed class SpecialFilter : IFilter<Special>
                {
                    public Expression<Func<Special, bool>> Filter(ReadContext context) => s => s.Id > 0;
                }
            }

            """);
        const string Context = "namespace Shop { [ApiContext] public class ShopContext : DbContext { public ShopContext(DbContextOptions<ShopContext> options) : base(options) { } public DbSet<Product> Products => Set<Product>(); } }";

        var run = RunWithReferences([library.Reference], Context, Product);
        var diagnostics = await Analyze([library], Context, Product);

        run.Problems.Should().NotBeEmpty().And.OnlyContain(p => p.Contains("CS0436", StringComparison.Ordinal));
        Diagnostics(run).Should().BeEmpty();
        run.Single.Should().NotContain("global::Shop.Gate").And.NotContain(".DerivedFilter<");
        diagnostics.Should().OnlyContain(d => d.Id == "LMG039" && d.Severity == DiagnosticSeverity.Warning && d.Location == Location.None);
        diagnostics.Select(Message).Should().Equal(
            "'Shop.Gate' in assembly 'LinkedHooks' names 'Shop.Product' of assembly 'LinkedHooks', but 'Shop.Product' names another type in this project, as when a source file is linked into both projects; nothing 'Shop.Gate' declares for 'Shop.Product' is registered; declare 'Shop.Product' in one project and reference it from the other",
            "'Shop.SpecialFilter' in assembly 'LinkedHooks' names 'Shop.Product' of assembly 'LinkedHooks', but 'Shop.Product' names another type in this project, as when a source file is linked into both projects; nothing 'Shop.SpecialFilter' declares for 'Shop.Product' is registered; declare 'Shop.Product' in one project and reference it from the other");
    }

    [Fact]
    public async Task Caller_context_for_a_linked_copy_of_a_value_type_is_not_registered_and_reports_LMG039()
    {
        // The caller value type is declared in the context's project and linked into the library.
        const string Tenant = "namespace Shop { public sealed record Tenant(int Id); }";
        var library = BuildLibrary(
            "LinkedHooks",
            generate: true,
            [],
            Tenant,
            """
            namespace Shop
            {
                public sealed class LinkedTenantContext : ICallerContext<Tenant>
                {
                    public ValueTask Apply(Tenant value, System.Threading.CancellationToken cancellationToken) => default;
                }
            }

            """);
        const string Context = "namespace Shop { [ApiContext] public class ShopContext : DbContext { public ShopContext(DbContextOptions<ShopContext> options) : base(options) { } public DbSet<Category> Categories => Set<Category>(); } public class Category { public int Id { get; set; } } public sealed record Tenant(int Id); }";

        var run = RunWithReferences([library.Reference], Context);
        var diagnostics = await Analyze([library], Context);

        run.Problems.Should().BeEmpty();
        Diagnostics(run).Should().BeEmpty();
        run.Single.Should().NotContain("LinkedTenantContext");
        var diagnostic = diagnostics.Should().ContainSingle().Subject;
        diagnostic.Id.Should().Be("LMG039");
        Message(diagnostic).Should().Be(
            "'Shop.LinkedTenantContext' in assembly 'LinkedHooks' names 'Shop.Tenant' of assembly 'LinkedHooks', but 'Shop.Tenant' names another type in this project, as when a source file is linked into both projects; nothing 'Shop.LinkedTenantContext' declares for 'Shop.Tenant' is registered; declare 'Shop.Tenant' in one project and reference it from the other");
    }

    [Fact]
    public async Task Stale_listing_reports_LMG035()
    {
        // A library built by an older generator: its attribute lists a type that is gone from the references of the
        // context's project, a class that is no longer a hook, and one that is no longer public.
        var hooks = StaleHooksLibrary();

        var run = RunWithReferences([hooks.Reference], Context);
        var diagnostics = await Analyze([hooks], Context);

        run.Problems.Should().BeEmpty();
        EntityBlock(run.Single, "Products").Should().Contain(".Filter<global::Shop.ActiveOnlyFilter>()");
        diagnostics.Should().OnlyContain(d => d.Id == "LMG035" && d.Severity == DiagnosticSeverity.Warning && d.Location == Location.None);
        diagnostics.Select(Message).Should().Equal(
            "'Shop.Gone' is listed by assembly 'Hooks' but is not a hook or caller context class that can be registered; rebuild 'Hooks'",
            "'Shop.Hidden' is listed by assembly 'Hooks' but is not a hook or caller context class that can be registered; rebuild 'Hooks'",
            "'Shop.Plain' is listed by assembly 'Hooks' but is not a hook or caller context class that can be registered; rebuild 'Hooks'");
    }

    [Fact]
    public async Task A_stale_type_listed_by_two_assemblies_reports_LMG035_twice()
    {
        // Wiring counts a type listed twice once, but each stale listing is reported, so that each assembly is rebuilt.
        var gone = BuildLibrary("Gone", generate: false, [], "namespace Shop { public sealed class Gone { } }");
        const string Listing = "[assembly: LittleMonkeyGene.LittleMonkeyGeneHooks(typeof(Shop.Gone))]";
        var first = BuildLibrary("First", generate: false, [gone.Reference], Listing);
        var second = BuildLibrary("Second", generate: false, [gone.Reference], Listing);

        var diagnostics = await Analyze([first, second], Context, Entities);

        diagnostics.Should().OnlyContain(d => d.Id == "LMG035" && d.Severity == DiagnosticSeverity.Warning && d.Location == Location.None);
        diagnostics.Select(Message).Should().Equal(
            "'Shop.Gone' is listed by assembly 'First' but is not a hook or caller context class that can be registered; rebuild 'First'",
            "'Shop.Gone' is listed by assembly 'Second' but is not a hook or caller context class that can be registered; rebuild 'Second'");
    }

    [Fact]
    public async Task Referenced_authorizer_on_a_type_between_two_entities_reports_LMG009()
    {
        // Registered on Dogs through its base type Mammal, but a Mammal that is not a Dog, reached through Animals,
        // skips it.
        var library = ZooLibrary("public sealed class MammalGate : IAuthorize<Mammal> { public ValueTask<HookResult> Authorize(AuthorizeContext context) => HookResult.Continue; }");

        var run = RunWithReferences([library.Reference], ZooContext("Animals", "Dogs"));
        var diagnostics = await Analyze([library], ZooContext("Animals", "Dogs"));

        run.Problems.Should().BeEmpty();
        EntityBlock(run.Single, "Dogs").Should().Contain(".BaseAuthorize<global::Zoo.Mammal, global::Zoo.MammalGate>()");
        var diagnostic = diagnostics.Should().ContainSingle().Subject;
        diagnostic.Id.Should().Be("LMG009");
        diagnostic.Severity.Should().Be(DiagnosticSeverity.Warning);
        diagnostic.Location.Should().Be(Location.None);
        Message(diagnostic).Should().Be(
            "'Zoo.MammalGate' in assembly 'ZooHooks' implements IAuthorize for 'Zoo.Mammal', a type derived from an entity; it is not applied to a 'Zoo.Mammal' reached through the set of the entity it derives from, only filters are");
    }

    [Fact]
    public async Task Referenced_validator_on_a_derived_type_without_a_set_reports_LMG009()
    {
        var library = ZooLibrary("public sealed class DogCheck : IValidate<Dog> { public ValueTask<HookResult> Validate(Dog item, WriteContext<Dog> context) => HookResult.Continue; }");

        var run = RunWithReferences([library.Reference], ZooContext("Animals"));
        var diagnostics = await Analyze([library], ZooContext("Animals"));

        run.Problems.Should().BeEmpty();
        run.Single.Should().NotContain("TryAddScoped<global::Zoo.DogCheck>");
        var diagnostic = diagnostics.Should().ContainSingle().Subject;
        diagnostic.Id.Should().Be("LMG009");
        diagnostic.Severity.Should().Be(DiagnosticSeverity.Warning);
        diagnostic.Location.Should().Be(Location.None);
        Message(diagnostic).Should().Be(
            "'Zoo.DogCheck' in assembly 'ZooHooks' implements IValidate for 'Zoo.Dog', a type derived from an entity; it is not applied to a 'Zoo.Dog' reached through the set of the entity it derives from, only filters are");
    }

    [Theory]
    [InlineData("Animals")]
    [InlineData("Animals", "Dogs")]
    public async Task Referenced_filter_on_a_derived_type_reports_nothing(params string[] sets)
    {
        // Filters are applied to a derived type through the base set, so they are not LMG009's concern.
        var library = ZooLibrary(
            "public sealed class MammalFilter : IFilter<Mammal> { public Expression<Func<Mammal, bool>> Filter(ReadContext context) => m => m.Id > 0; }",
            "public sealed class DogFilter : IAsyncFilter<Dog> { public ValueTask<Expression<Func<Dog, bool>>> FilterAsync(ReadContext context) => new(d => d.Id > 0); }");

        var run = RunWithReferences([library.Reference], ZooContext(sets));

        run.Problems.Should().BeEmpty();
        Diagnostics(run).Should().BeEmpty();
        (await Analyze([library], ZooContext(sets))).Should().BeEmpty();
        EntityBlock(run.Single, "Animals").Should().Contain(".DerivedFilter<global::Zoo.Mammal, global::Zoo.MammalFilter>()");
    }

    [Theory]
    [InlineData("LMG035")]
    [InlineData("LMG009")]
    [InlineData("LMG036")]
    [InlineData("LMG039")]
    public void The_generator_reports_no_referenced_hook_diagnostics(string rule)
    {
        // The analyzers report these; the generator only wires.
        var (references, sources) = Scenario(rule);

        var run = RunWithReferences(references.Select(static r => r.Reference), sources);

        // A linked file is reported by the compiler (CS0436) wherever generated code names its type.
        run.Problems.Should().OnlyContain(p => p.Contains("CS0436", StringComparison.Ordinal));
        Diagnostics(run).Should().BeEmpty();
    }

    [Theory]
    [InlineData("LMG035")]
    [InlineData("LMG009")]
    [InlineData("LMG036")]
    [InlineData("LMG039")]
    public async Task Referenced_diagnostics_are_silent_when_the_only_context_is_generic(string rule)
    {
        // Generated code cannot name a generic context (LMG011), so nothing is wired and nothing referenced is read.
        var (references, sources) = Scenario(rule, genericContext: true);

        var run = RunWithReferences(references.Select(static r => r.Reference), sources);
        var diagnostics = await Analyze(references, sources);

        Diagnostics(run).Should().BeEmpty();
        diagnostics.Select(static d => d.Id).Should().Equal("LMG011");
    }

    [Fact]
    public void Referenced_source_is_registered()
    {
        var hooks = HooksLibrary();

        var run = RunWithReferences([hooks.Reference, SourcesLibrary("Sources", hooks, "ProductView").Reference], Context);

        run.Problems.Should().BeEmpty();
        Diagnostics(run).Should().BeEmpty();
        Regex.Count(run.Single, Regex.Escape("TryAddScoped<global::Shop.ProductView>(services);")).Should().Be(1);
        EntityBlock(run.Single, "Products").Should().Contain(".Source<global::Shop.ProductView>()");
        EntityBlockOrEmpty(run.Single, "Categories").Should().NotContain("ProductView");
    }

    [Fact]
    public async Task Local_and_referenced_sources_for_one_entity_report_LMG036()
    {
        var hooks = HooksLibrary();

        var diagnostics = await Analyze([hooks, SourcesLibrary("Sources", hooks, "ProductView")], Context, QuerySource("ProductSql"));

        var diagnostic = diagnostics.Should().ContainSingle().Subject;
        diagnostic.Id.Should().Be("LMG036");
        diagnostic.Severity.Should().Be(DiagnosticSeverity.Error);
        diagnostic.Location.Should().Be(Location.None);
        Message(diagnostic).Should().Be(
            "'Shop.Product' has more than one IQuerySource: 'Shop.ProductSql' in assembly 'Sample', 'Shop.ProductView' in assembly 'Sources'; an entity has at most one source");
    }

    [Fact]
    public async Task Sources_for_one_entity_from_two_referenced_assemblies_report_LMG036()
    {
        var (references, sources) = Scenario("LMG036");

        var diagnostics = await Analyze(references, sources);

        var diagnostic = diagnostics.Should().ContainSingle().Subject;
        diagnostic.Id.Should().Be("LMG036");
        diagnostic.Severity.Should().Be(DiagnosticSeverity.Error);
        diagnostic.Location.Should().Be(Location.None);
        Message(diagnostic).Should().Be(
            "'Shop.Product' has more than one IQuerySource: 'Shop.ProductCopy' in assembly 'MoreSources', 'Shop.ProductView' in assembly 'Sources'; an entity has at most one source");
    }

    [Fact]
    public void Two_local_sources_are_left_to_the_analyzer()
    {
        // HookClassAnalyzer reports LMG036 at both classes; the generator reports nothing.
        var run = RunWithReferences([HooksLibrary().Reference], Context, QuerySource("ProductSql"), QuerySource("ProductView"));

        Diagnostics(run).Should().BeEmpty();
    }

    [Fact]
    public async Task Two_local_and_one_referenced_source_report_LMG036_at_each_local_and_once_for_all()
    {
        // Both rules report: at each local source, naming the local ones, and once, naming all three with their
        // assemblies.
        var hooks = HooksLibrary();
        Library[] references = [hooks, SourcesLibrary("Sources", hooks, "ProductView")];
        string[] sources = [Context, QuerySource("ProductSql"), QuerySource("ProductTable")];

        var analyzed = await Analyze(references, sources);

        analyzed.Should().OnlyContain(static d => d.Id == "LMG036" && d.Severity == DiagnosticSeverity.Error);
        analyzed.Select(static d => (d.Location == Location.None ? "None" : d.Location.SourceTree!.GetText().ToString(d.Location.SourceSpan)) + ": " + Message(d))
            .Should().BeEquivalentTo(
                "ProductSql: 'Shop.Product' has more than one IQuerySource: 'Shop.ProductSql', 'Shop.ProductTable'; an entity has at most one source",
                "ProductTable: 'Shop.Product' has more than one IQuerySource: 'Shop.ProductSql', 'Shop.ProductTable'; an entity has at most one source",
                "None: 'Shop.Product' has more than one IQuerySource: 'Shop.ProductSql' in assembly 'Sample', 'Shop.ProductTable' in assembly 'Sample', 'Shop.ProductView' in assembly 'Sources'; an entity has at most one source");
    }

    // The compiler takes a class for generated code by its file name, a header comment or the GeneratedCode attribute;
    // the generator wires it either way, so the analyzers count it as they count any local class.
    [Theory]
    [InlineData("ProductSql.g.cs", "")]
    [InlineData("ProductSql.Designer.cs", "")]
    [InlineData("ProductSql.cs", "// <auto-generated/>\n")]
    [InlineData("ProductSql.cs", "[System.CodeDom.Compiler.GeneratedCode(\"x\", \"1\")]")]
    public async Task Local_source_in_a_generated_code_file_still_counts_against_a_referenced_one(string path, string marker)
    {
        var hooks = HooksLibrary();
        var source = marker.StartsWith("//", StringComparison.Ordinal)
            ? marker + QuerySource("ProductSql")
            : QuerySource("ProductSql").Replace("public sealed class", marker + " public sealed class", StringComparison.Ordinal);

        var diagnostics = await Analyze([hooks, SourcesLibrary("Sources", hooks, "ProductView")], ("Context.cs", Context), (path, source));

        var diagnostic = diagnostics.Should().ContainSingle().Subject;
        diagnostic.Id.Should().Be("LMG036");
        diagnostic.Severity.Should().Be(DiagnosticSeverity.Error);
        diagnostic.Location.Should().Be(Location.None);
        Message(diagnostic).Should().Be(
            "'Shop.Product' has more than one IQuerySource: 'Shop.ProductSql' in assembly 'Sample', 'Shop.ProductView' in assembly 'Sources'; an entity has at most one source");
    }

    [Fact]
    public async Task Local_copy_of_a_listed_class_in_a_generated_code_file_is_reported_where_it_is()
    {
        // A local copy of a class a referenced assembly lists counts as the local class, at its own location, wherever
        // the file is; the referenced listing of it is not counted again.
        var hooks = HooksLibrary();

        var sources = await Analyze(
            [hooks, SourcesLibrary("Sources", hooks, "ProductView")],
            ("Context.cs", Context),
            ("ProductSql.cs", QuerySource("ProductSql")),
            ("ProductView.g.cs", QuerySource("ProductView")));
        var zoo = ZooLibrary(MammalGate);
        var gates = await Analyze([zoo], ("Zoo.cs", ZooContext("Animals", "Dogs")), ("Gate.g.cs", "namespace Zoo { " + MammalGate + " }"));

        sources.Should().OnlyContain(static d => d.Id == "LMG036" && d.Severity == DiagnosticSeverity.Error);
        sources.Select(Located).Should().BeEquivalentTo(
            "ProductSql.cs ProductSql: 'Shop.Product' has more than one IQuerySource: 'Shop.ProductSql', 'Shop.ProductView'; an entity has at most one source",
            "ProductView.g.cs ProductView: 'Shop.Product' has more than one IQuerySource: 'Shop.ProductSql', 'Shop.ProductView'; an entity has at most one source");
        var gate = gates.Should().ContainSingle().Subject;
        gate.Id.Should().Be("LMG009");
        gate.Severity.Should().Be(DiagnosticSeverity.Warning);
        Located(gate).Should().Be(
            "Gate.g.cs MammalGate: 'MammalGate' in assembly 'Sample' implements IAuthorize for 'Mammal', a type derived from an entity; it is not applied to a 'Mammal' reached through the set of the entity it derives from, only filters are");
    }

    [Fact]
    public async Task Hook_class_from_another_generator_is_checked_but_not_wired()
    {
        // The residual of D1 (#53): the analyzers see the output of every generator, but the generator sees only that
        // of other generators' post-initialization step. A class another generator adds later is counted here but
        // never wired; its LMG036 is reported once, for all sources, as for any local one.
        var hooks = HooksLibrary();

        var (diagnostics, output) = await AnalyzeWithGeneratorDiagnostics(
            [hooks.Reference, SourcesLibrary("Sources", hooks, "ProductView").Reference],
            [new OtherGenerator("OtherPlain.cs", "OtherPlain", postInitialization: false)],
            ("Context.cs", Context));

        diagnostics.Select(Located).Should().Equal(
            "None: 'Shop.Product' has more than one IQuerySource: 'Shop.OtherPlain' in assembly 'Sample', 'Shop.ProductView' in assembly 'Sources'; an entity has at most one source");
        var generated = GeneratedApi(output);
        generated.Should().NotContain(".Source<global::Shop.OtherPlain>()");
        generated.Should().Contain(".Source<global::Shop.ProductView>()");
    }

    [Fact]
    public async Task Post_initialization_source_of_another_generator_is_checked_and_wired()
    {
        // Unlike the class above, a class another generator adds in its post-initialization step is wired, so the
        // analyzers check it, even in a generated-code file.
        var hooks = HooksLibrary();

        var (diagnostics, output) = await AnalyzeWithGeneratorDiagnostics(
            [hooks.Reference, SourcesLibrary("Sources", hooks, "ProductView").Reference],
            [new OtherGenerator("OtherPost.g.cs", "OtherPost", postInitialization: true)],
            ("Context.cs", Context));

        diagnostics.Select(Located).Should().Equal(
            "None: 'Shop.Product' has more than one IQuerySource: 'Shop.OtherPost' in assembly 'Sample', 'Shop.ProductView' in assembly 'Sources'; an entity has at most one source");
        GeneratedApi(output).Should().Contain(".Source<global::Shop.OtherPost>()");
    }

    [Fact]
    public async Task Referenced_source_not_on_an_exposed_entity_is_only_logged()
    {
        // A hook library may serve several contexts: a source for an interface of an entity here, or for a type of no
        // entity here, may be meant for a context where it is an exposed entity. Neither is registered nor reported;
        // the startup check logs both as unused.
        var hooks = HooksLibrary();
        const string Sources = """
            namespace Shop
            {
                public sealed class Wide : IQuerySource<ITenantOwned>
                {
                    public System.Linq.IQueryable<ITenantOwned> Source(ReadContext context) => context.DbContext.Set<Product>();
                }

                public sealed class SupplierSource : IQuerySource<Supplier>
                {
                    public System.Linq.IQueryable<Supplier> Source(ReadContext context) => context.DbContext.Set<Supplier>();
                }
            }

            """;
        var library = BuildLibrary("Sources", generate: true, [hooks.Reference], Sources);

        var run = RunWithReferences([hooks.Reference, library.Reference], Context);

        run.Problems.Should().BeEmpty();
        Diagnostics(run).Should().BeEmpty();
        (await Analyze([hooks, library], Context)).Should().BeEmpty();
        run.Single.Should().NotContain(".Source<")
            .And.Contain("builder.UnusedReferencedHook(\"Shop.Wide\", \"Sources\", nameof(global::Shop.ShopContext));")
            .And.Contain("builder.UnusedReferencedHook(\"Shop.SupplierSource\", \"Sources\", nameof(global::Shop.ShopContext));");
    }

    [Theory]
    [InlineData("Dog", "Animals")]
    [InlineData("Animal", "Dogs")]
    public async Task Referenced_source_on_a_derived_or_base_type_reports_nothing_and_is_only_logged(string argument, string set)
    {
        // Neither LMG038 nor LMG009: in a context that exposes the type, the same library's source applies.
        var library = ZooLibrary($"public sealed class ZooSource : IQuerySource<{argument}> {{ public System.Linq.IQueryable<{argument}> Source(ReadContext context) => context.DbContext.Set<{argument}>(); }}");

        var run = RunWithReferences([library.Reference], ZooContext(set));

        run.Problems.Should().BeEmpty();
        Diagnostics(run).Should().BeEmpty();
        (await Analyze([library], ZooContext(set))).Should().BeEmpty();
        run.Single.Should().NotContain(".Source<")
            .And.Contain("builder.UnusedReferencedHook(\"Zoo.ZooSource\", \"ZooHooks\", nameof(global::Zoo.ZooContext));");
    }

    [Fact]
    public async Task Referenced_hook_and_source_on_an_entity_only_a_private_context_exposes_are_not_reported()
    {
        // The generator wires nothing for the private context, so neither the library's hook on a type derived from its
        // entity nor its source is applied; the startup check logs both. ShopContext must be there: without a context
        // that gets generated code the analyzers compare nothing.
        var hooks = HooksLibrary();
        const string Things = """
            namespace Shop
            {
                public class Thing { public int Id { get; set; } }

                public class ThingMid : Thing { }

                public sealed class ThingRef : IQuerySource<Thing>
                {
                    public System.Linq.IQueryable<Thing> Source(ReadContext context) => context.DbContext.Set<Thing>();
                }

                public sealed class MidRef : IValidate<ThingMid>
                {
                    public ValueTask<HookResult> Validate(ThingMid item, WriteContext<ThingMid> context) => HookResult.Continue;
                }
            }

            """;
        var things = BuildLibrary("ThingHooks", generate: true, [], Things);
        const string Project = """
            namespace Shop
            {
                public class Outer
                {
                    [ApiContext]
                    private class Db : DbContext
                    {
                        public DbSet<Thing> Things => Set<Thing>();
                    }
                }

                public sealed class ThingA : IQuerySource<Thing>
                {
                    public System.Linq.IQueryable<Thing> Source(ReadContext context) => context.DbContext.Set<Thing>();
                }
            }

            """;
        MetadataReference[] references = [hooks.Reference, things.Reference];

        var run = RunWithReferences(references, Context, Project);
        var diagnostics = await AnalyzeWithGeneratorDiagnostics(references, Context, Project);

        run.Problems.Should().BeEmpty();
        diagnostics.Select(static d => d.Id + " @" + d.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(d.Location.SourceSpan))
            .Should().Equal("LMG019 @Db", "LMG038 @ThingA");
        diagnostics.Single(static d => d.Id == "LMG038").GetMessage(System.Globalization.CultureInfo.InvariantCulture).Should().Be(
            "'ThingA' implements IQuerySource<Thing>, which is not an exposed entity; a query source applies only to the entity type itself");
        run.Single.Should()
            .Contain("builder.UnusedReferencedHook(\"Shop.ThingRef\", \"ThingHooks\", nameof(global::Shop.ShopContext));")
            .And.Contain("builder.UnusedReferencedHook(\"Shop.MidRef\", \"ThingHooks\", nameof(global::Shop.ShopContext));");
    }

    [Fact]
    public async Task Referenced_required_caller_context_reports_LMG017()
    {
        const string Chains = """
            namespace Shop
            {
                public class Use
                {
                    public async Task M(IApi<ShopContext> api, System.Security.Claims.ClaimsPrincipal user)
                    {
                        await api.For(user).Query<Product>().ToListAsync();
                        await api.For(user).For(new Tenant(1)).Query<Product>().ToListAsync();
                    }
                }
            }

            """;

        var diagnostics = await AnalyzeWithReferences([HooksLibrary().Reference], Context, Chains);

        diagnostics.Should().Equal(["LMG017:api.For(user).Query<Product>().ToListAsync()"]);
    }

    [Fact]
    public async Task Referenced_optional_caller_context_reports_nothing()
    {
        const string Optional = """
            namespace Shop
            {
                public sealed record Tenant(int Id);

                [OptionalCallerContext]
                public sealed class TenantContext : ICallerContext<Tenant>
                {
                    public ValueTask Apply(Tenant value, System.Threading.CancellationToken cancellationToken) => default;
                }
            }

            """;
        var library = BuildLibrary("Optional", generate: true, [], Entities, Optional);

        var diagnostics = await AnalyzeWithReferences(
            [library.Reference],
            Context,
            "namespace Shop { public class Use { public async Task M(IApi<ShopContext> api, System.Security.Claims.ClaimsPrincipal user) => await api.For(user).Query<Product>().ToListAsync(); } }");

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public void Hook_body_edit_keeps_outputs_cached()
    {
        var first = RunWithReferences([HooksLibrary().Reference], Context, LocalFilter);

        var (generated, reasons) = Rerun(first, 1, text => text.Replace("p => p.Id > 0", "p => p.Id >= 1", StringComparison.Ordinal));

        generated.Should().Equal(first.Generated);
        reasons.Should().NotBeEmpty();
        reasons.Should().OnlyContain(
            reason => reason == IncrementalStepRunReason.Cached || reason == IncrementalStepRunReason.Unchanged,
            "an edit to a hook body must not re-run emission, referenced hooks included");
    }

    [Fact]
    public async Task Output_compiles_and_runs()
    {
        var library = HooksLibrary();
        var run = RunWithReferences([library.Reference], Context, """
            namespace Shop
            {
                using System.Linq;
                using System.Threading;
                using Microsoft.Extensions.DependencyInjection;
                using Microsoft.Extensions.Logging;

                public static class Runtime
                {
                    public static async Task<string> RunAsync(Action<DbContextOptionsBuilder> database, List<string> logs, CancellationToken cancellationToken)
                    {
                        var services = new ServiceCollection();
                        services.AddDbContext<ShopContext>(database);
                        services.AddSingleton<ILoggerFactory>(new Loggers(logs));
                        services.AddShopContextApi();
                        using var provider = services.BuildServiceProvider();

                        // An in-process-only host validates at startup itself; a second check logs nothing again.
                        provider.ValidateShopContextApi();
                        provider.ValidateShopContextApi();
                        using (var scope = provider.CreateScope())
                        {
                            var db = scope.ServiceProvider.GetRequiredService<ShopContext>();
                            db.Database.EnsureCreated();
                            db.Categories.Add(new Category { Id = 1, Name = "Tools" });
                            db.Products.Add(new Product { Id = 1, Name = "Hammer", CategoryId = 1, TenantId = 1 });
                            db.Products.Add(new Product { Id = 2, Name = "Saw", CategoryId = 1, TenantId = 1, Discontinued = true });
                            db.Products.Add(new Product { Id = 3, Name = "Drill", CategoryId = 1, TenantId = 2 });
                            await db.SaveChangesAsync(cancellationToken);
                        }

                        var caller = provider.GetRequiredService<IApi<ShopContext>>()
                            .For(new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity("test")))
                            .For(new Tenant(1));
                        var result = await caller.Query<Product>().OrderBy(p => p.Id).ToListAsync(cancellationToken);
                        return result.IsSuccess + ":" + string.Join(",", result.Value.Select(p => p.Name));
                    }

                    private sealed class Loggers(List<string> logs) : ILoggerFactory, ILogger
                    {
                        public ILogger CreateLogger(string categoryName) => this;

                        public void AddProvider(ILoggerProvider provider)
                        {
                        }

                        public void Dispose()
                        {
                        }

                        public IDisposable? BeginScope<TState>(TState state)
                            where TState : notnull
                            => null;

                        public bool IsEnabled(LogLevel logLevel) => true;

                        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                            => logs.Add($"{logLevel} {eventId.Id}: {formatter(state, exception)}");
                    }
                }
            }
            """);
        run.Problems.Should().BeEmpty();
        var runAsync = Load(run, library).GetType("Shop.Runtime", throwOnError: true)!.GetMethod("RunAsync")!;
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var database = new Action<DbContextOptionsBuilder>(options => options.UseSqlite(connection));

        var logs = new List<string>();
        var result = await (Task<string>)runAsync.Invoke(null, [database, logs, TestContext.Current.CancellationToken])!;

        // ActiveOnlyFilter hides the saw and TenantOneFilter, registered on ITenantOwned, hides the drill.
        result.Should().Be("True:Hammer");
        logs.Where(l => l.Contains("Hook ", StringComparison.Ordinal)).Should().Equal(
            "Information 6: Hook Shop.SupplierFilter from Hooks matches no entity of ShopContext; it is not used.");
    }

    // Listed classes limited to other contexts
    [Fact]
    public void A_listed_hook_for_another_context_is_logged_as_unused()
    {
        var data = LimitedData();
        var run = RunWithReferences([data.Reference, LimitedHooks(data, "SupplierAudit : IAfterUpdate<Supplier>, IForContext<ShopContext>").Reference], LimitedZoo);
        var control = RunWithReferences([data.Reference, LimitedHooks(data, "SupplierAudit : IAfterUpdate<Supplier>").Reference], LimitedZoo);

        // ZooContext is in the global namespace, where nameof(global::ZooContext) does not compile (CS8083), so its name
        // is written as a literal.
        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("builder.UnusedReferencedHook(\"Hooks.SupplierAudit\", \"Hooks\", \"ZooContext\");")
            .And.NotContain("TryAddScoped<global::Hooks.SupplierAudit>")
            .And.NotContain("builder.UnusedReferencedCallerContext(");
        EntityBlock(control.Single, "Suppliers").Should().Contain(".AfterUpdate<global::Hooks.SupplierAudit>()");
        control.Single.Should().NotContain("builder.UnusedReferencedHook(");
    }

    [Fact]
    public void A_listed_caller_context_for_another_context_is_logged_as_unused()
    {
        var data = LimitedData();
        var run = RunWithReferences([data.Reference, LimitedHooks(data, "TenantContext : ICallerContext<Tenant>, IForContext<ShopContext>").Reference], LimitedZoo);
        var control = RunWithReferences([data.Reference, LimitedHooks(data, "TenantContext : ICallerContext<Tenant>").Reference], LimitedZoo);

        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("builder.UnusedReferencedCallerContext(\"Hooks.TenantContext\", \"Hooks\", \"ZooContext\");")
            .And.NotContain("TryAddScoped<global::Hooks.TenantContext>")
            .And.NotContain("builder.UnusedReferencedHook(");
        control.Single.Should().Contain("builder.CallerContext<global::Hooks.Tenant, global::Hooks.TenantContext>();")
            .And.NotContain("builder.UnusedReferencedCallerContext(");
    }

    [Fact]
    public void A_listed_class_that_is_hook_and_caller_context_for_another_context_is_logged_for_both()
    {
        var data = LimitedData();
        var run = RunWithReferences([data.Reference, LimitedHooks(data, "TenantContext : IAfterUpdate<Supplier>, ICallerContext<Tenant>, IForContext<ShopContext>").Reference], LimitedZoo);

        run.Problems.Should().BeEmpty();
        Regex.Count(run.Single, Regex.Escape("builder.UnusedReferencedHook(\"Hooks.TenantContext\", \"Hooks\", \"ZooContext\");")).Should().Be(1);
        Regex.Count(run.Single, Regex.Escape("builder.UnusedReferencedCallerContext(\"Hooks.TenantContext\", \"Hooks\", \"ZooContext\");")).Should().Be(1);
        run.Single.Should().NotContain("TryAddScoped<global::Hooks.TenantContext>");
    }

    [Fact]
    public async Task A_listed_source_limited_to_a_context_and_a_local_one_that_meet_there_report_LMG036_once()
    {
        var data = SharedData();

        var diagnostics = await Analyze([data, LimitedSource(data)], SharedContexts, LocalSupplierSource(string.Empty));

        var diagnostic = diagnostics.Should().ContainSingle().Subject;
        diagnostic.Id.Should().Be("LMG036");
        diagnostic.Location.Should().Be(Location.None);
        Message(diagnostic).Should().Be(
            "'Supplier' has more than one IQuerySource: 'LocalSuppliers' in assembly 'Sample', 'Hooks.ZooSuppliers' in assembly 'Hooks'; an entity has at most one source");
    }

    [Fact]
    public async Task No_LMG036_for_a_listed_and_a_local_source_limited_to_different_contexts()
    {
        var data = SharedData();

        var diagnostics = await Analyze([data, LimitedSource(data)], SharedContexts, LocalSupplierSource(", IForContext<ShopContext>"));

        diagnostics.Should().BeEmpty();
    }

    [Theory]
    [InlineData("ZooContext", true)]
    [InlineData("BarnContext", false)]
    public async Task A_listed_hook_limited_to_a_context_gets_LMG009_only_for_that_contexts_entities(string limitedTo, bool reported)
    {
        // Lion derives from Zoo's Animal; Barn has no Animal. Limited to Barn, the validator is no hook on a derived
        // type of Barn's entities, so LMG009 does not apply there, as it does not for a local hook.
        const string Model = "public class Supplier { public int Id { get; set; } } public class Animal { public int Id { get; set; } } public class Lion : Animal { } "
            + "public class ZooContext : DbContext { public DbSet<Animal> Animals => Set<Animal>(); } public class BarnContext : DbContext { public DbSet<Supplier> Suppliers => Set<Supplier>(); }";
        var data = BuildLibrary("Data", generate: false, [], Model);
        var hooks = BuildLibrary(
            "Hooks",
            generate: true,
            [data.Reference],
            $"namespace Hooks {{ public sealed class LionCheck : IValidate<Lion>, IForContext<{limitedTo}> {{ public ValueTask<HookResult> Validate(Lion item, WriteContext<Lion> context) => HookResult.Continue; }} }}");

        var diagnostics = await Analyze([data, hooks], "[ApiContext<ZooContext>] public static class ZooApi { } [ApiContext<BarnContext>] public static class BarnApi { }");

        diagnostics.Select(static d => d.Id).Should().Equal(reported ? ["LMG009"] : []);
    }

    // A query source for Product, compiled into the context's project.
    private static string QuerySource(string name)
        => $"namespace Shop {{ public sealed class {name} : IQuerySource<Product> {{ public System.Linq.IQueryable<Product> Source(ReadContext context) => context.DbContext.Set<Product>(); }} }}";

    // A library without a marked context whose only hook is a query source for the hooks library's Product.
    private static Library SourcesLibrary(string name, Library hooks, string source)
        => BuildLibrary(name, generate: true, [hooks.Reference], QuerySource(source));

    private static Library HooksLibrary() => BuildLibrary("Hooks", generate: true, [], Entities, Hooks);

    // Supplier and an unmarked ShopContext in a library of their own, for the hooks that name ShopContext with IForContext.
    private static Library LimitedData()
        => BuildLibrary("Data", generate: false, [], "public class Supplier { public int Id { get; set; } } public class ShopContext : DbContext { public DbSet<Supplier> Suppliers => Set<Supplier>(); }");

    // Supplier and an unmarked ZooContext that exposes it, in a library of their own.
    private static Library SharedData()
        => BuildLibrary("Data", generate: false, [], "public class Supplier { public int Id { get; set; } } public class ZooContext : DbContext { public DbSet<Supplier> Suppliers => Set<Supplier>(); }");

    // A hook library whose only class is a query source for Supplier limited to ZooContext.
    private static Library LimitedSource(Library data)
        => BuildLibrary(
            "Hooks",
            generate: true,
            [data.Reference],
            "namespace Hooks { public sealed class ZooSuppliers : IQuerySource<Supplier>, IForContext<ZooContext> { public System.Linq.IQueryable<Supplier> Source(ReadContext context) => context.DbContext.Set<Supplier>(); } }");

    // A query source for Supplier compiled into the context's project, limited by the marker given.
    private static string LocalSupplierSource(string marker)
        => "public sealed class LocalSuppliers : IQuerySource<Supplier>" + marker + " { public System.Linq.IQueryable<Supplier> Source(ReadContext context) => context.DbContext.Set<Supplier>(); }";

    // A hook library with one class in namespace Hooks, declared with the given name and bases, which may implement
    // IAfterUpdate<Supplier> and ICallerContext<Tenant>.
    private static Library LimitedHooks(Library data, string declaration)
    {
        const string Members = " { public ValueTask<HookResult> AfterUpdate(Supplier item, WriteContext<Supplier> context) => HookResult.Continue; public ValueTask Apply(Tenant value, System.Threading.CancellationToken cancellationToken) => default; } }";
        return BuildLibrary("Hooks", generate: true, [data.Reference], "namespace Hooks { public sealed record Tenant(int Id); public sealed class " + declaration + Members);
    }

    // Dog : Mammal : Animal, with the given hooks, in a library without a marked context.
    private static Library ZooLibrary(params string[] hooks)
    {
        var source = "namespace Zoo { public class Animal { public int Id { get; set; } } public class Mammal : Animal { } public class Dog : Mammal { } "
            + string.Join(" ", hooks) + " }";
        return BuildLibrary("ZooHooks", generate: true, [], source);
    }

    private static string ZooContext(params string[] sets)
        => "namespace Zoo { [ApiContext] public class ZooContext : DbContext { public ZooContext(DbContextOptions<ZooContext> options) : base(options) { } "
            + string.Concat(sets.Select(set => $"public DbSet<{(set == "Dogs" ? "Dog" : "Animal")}> {set} => Set<{(set == "Dogs" ? "Dog" : "Animal")}>(); "))
            + "} }";

    // A library built by an older generator: its attribute lists a type that is gone from the references of the
    // context's project, a class that is no longer a hook, one that is no longer public, and a filter that still is.
    private static Library StaleHooksLibrary()
    {
        var gone = BuildLibrary("Gone", generate: false, [], "namespace Shop { public sealed class Gone { } }");
        return BuildLibrary(
            "Hooks",
            generate: false,
            [gone.Reference],
            Entities,
            Hooks,
            """
            [assembly: LittleMonkeyGene.LittleMonkeyGeneHooks(typeof(Shop.ActiveOnlyFilter), typeof(Shop.Gone), typeof(Shop.Hidden), typeof(Shop.Plain))]

            namespace Shop
            {
                public sealed class Plain { }

                internal sealed class Hidden : IFilter<Product>
                {
                    public Expression<Func<Product, bool>> Filter(ReadContext context) => p => true;
                }
            }

            """);
    }

    // The references and sources of a project in which the analyzers report the given referenced-hook rule; with a
    // generic context in place of the marked one, nothing gets generated code.
    private static (Library[] References, string[] Sources) Scenario(string rule, bool genericContext = false)
    {
        switch (rule)
        {
            case "LMG035":
                return ([StaleHooksLibrary()], [genericContext ? Generic(Context, "ShopContext") : Context]);
            case "LMG009":
                var zoo = ZooLibrary("public sealed class MammalGate : IAuthorize<Mammal> { public ValueTask<HookResult> Authorize(AuthorizeContext context) => HookResult.Continue; }");
                var context = ZooContext("Animals", "Dogs");
                return ([zoo], [genericContext ? Generic(context, "ZooContext") : context]);
            case "LMG039":
                // The context project's operation, linked into a hook library that authorizes it and the shared entity.
                const string Operation = """
                    namespace Shop
                    {
                        public sealed class Discontinue : IBoundAction<Product, NoArgs, Product>
                        {
                            public ValueTask<ApiResult<Product>> InvokeAsync(Product entity, NoArgs args, ActionContext context, System.Threading.CancellationToken cancellationToken) => new(entity);
                        }
                    }

                    """;
                var entities = BuildLibrary("Entities", generate: false, [], Entities);
                var linked = BuildLibrary(
                    "LinkedHooks",
                    generate: true,
                    [entities.Reference],
                    Operation,
                    """
                    namespace Shop
                    {
                        public sealed class Gate : IAuthorize<Discontinue>, IAuthorize<Product>
                        {
                            public ValueTask<HookResult> Authorize(AuthorizeContext context) => HookResult.Continue;
                        }
                    }

                    """);

                // An operation in a project whose only context is generic is LMG030's, so that variant leaves it out.
                return ([entities, linked], genericContext ? [Generic(Context, "ShopContext")] : [Context, Operation]);
            default:
                var hooks = HooksLibrary();
                return (
                    [hooks, SourcesLibrary("Sources", hooks, "ProductView"), SourcesLibrary("MoreSources", hooks, "ProductCopy")],
                    [genericContext ? Generic(Context, "ShopContext") : Context]);
        }
    }

    // Makes a marked context generic, so that generated code cannot name it (LMG011).
    private static string Generic(string context, string name)
        => context
            .Replace($"class {name} ", $"class {name}<T> ", StringComparison.Ordinal)
            .Replace($"DbContextOptions<{name}>", $"DbContextOptions<{name}<T>>", StringComparison.Ordinal);

    // The analyzer diagnostics of a project that references the given libraries, after the generator ran, ordered by
    // message.
    private static async Task<Diagnostic[]> Analyze(IEnumerable<Library> references, params string[] sources)
        => [.. (await AnalyzeWithGeneratorDiagnostics(references.Select(static r => r.Reference), sources)).OrderBy(Message, StringComparer.Ordinal)];

    // The same, over sources compiled under their file paths.
    private static async Task<Diagnostic[]> Analyze(IEnumerable<Library> references, params (string Path, string Text)[] sources)
        => [.. (await AnalyzeWithGeneratorDiagnostics(references.Select(static r => r.Reference), sources)).OrderBy(Message, StringComparer.Ordinal)];

    // A diagnostic as "file reported-text: message", or "None: message" for one without a location.
    private static string Located(Diagnostic diagnostic)
        => diagnostic.Location == Location.None
            ? "None: " + Message(diagnostic)
            : $"{diagnostic.Location.SourceTree!.FilePath} {diagnostic.Location.SourceTree.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan)}: {Message(diagnostic)}";

    // The generator's own file in the output of a run with other generators.
    private static string GeneratedApi(Compilation output)
        => output.SyntaxTrees.Single(static t => t.FilePath.EndsWith("Api.g.cs", StringComparison.Ordinal)).ToString();

    private static string Message(Diagnostic diagnostic)
        => diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture);

    private static Diagnostic[] Diagnostics(GeneratorRun run)
        => [.. run.Driver.GetRunResult().Diagnostics.OrderBy(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparer.Ordinal)];

    // Another generator that adds a query source for Product, in its main or its post-initialization step.
    private sealed class OtherGenerator(string hintName, string name, bool postInitialization) : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var text = $"namespace Shop {{ public sealed class {name} : LittleMonkeyGene.IQuerySource<Product> {{ public System.Linq.IQueryable<Product> Source(LittleMonkeyGene.ReadContext context) => context.DbContext.Set<Product>(); }} }}";
            if (postInitialization)
            {
                context.RegisterPostInitializationOutput(output => output.AddSource(hintName, text));
            }
            else
            {
                context.RegisterSourceOutput(context.CompilationProvider, (output, _) => output.AddSource(hintName, text));
            }
        }
    }
}
