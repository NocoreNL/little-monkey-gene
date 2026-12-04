using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using static LittleMonkeyGene.Generators.Tests.GeneratorHarness;

namespace LittleMonkeyGene.Generators.Tests;

public class ODataGeneratorTests
{
    private const string Tenant = "public sealed record Tenant(int Id);";

    [Fact]
    public void Emits_nothing_without_the_odata_package()
        => RunOData(withPackage: false, Model).Generated.Should().BeEmpty();

    [Fact]
    public void Emits_nothing_without_a_marked_context()
        => RunOData(withPackage: true, Model.Replace("[ApiContext]", string.Empty)).Generated.Should().BeEmpty();

    [Fact]
    public void Emits_the_table_for_the_harness_model()
    {
        var run = RunOData(withPackage: true, Model);
        run.Problems.Should().BeEmpty();
        var text = run.Single;
        text.Should().Contain("public static partial class ShopContextOData");
        text.Should().Contain("public static global::Microsoft.Extensions.DependencyInjection.IServiceCollection AddShopContextOData(this global::Microsoft.Extensions.DependencyInjection.IServiceCollection services)");
        text.Should().Contain("global::LittleMonkeyGene.ODataServiceCollectionExtensions.AddOData<global::Shop.ShopContext>(");
        text.Should().Contain("new global::LittleMonkeyGene.ODataProperty<global::Shop.Product, double>(\"Price\"");
        text.Should().Contain("ODataCollection<global::Shop.Category, global::Shop.Product>(\"Products\"");
        text.Should().Contain("new global::LittleMonkeyGene.ODataReference<global::Shop.Product, global::Shop.Category>(\"Category\", static e => e.Category)");
    }

    [Fact]
    public void Add_method_registers_the_api_first()
        => RunOData(withPackage: true, Model).Single.Should().Contain("global::Shop.ShopContextApi.AddShopContextApi(services);");

    [Fact]
    public void Generated_code_compiles_when_the_host_calls_only_the_adapter_method()
        => RunOData(withPackage: true, Model, "namespace Shop { static class Host { static void Configure(Microsoft.Extensions.DependencyInjection.IServiceCollection s) => s.AddShopContextOData(); } }")
            .Problems.Should().BeEmpty();

    [Fact]
    public void Add_method_of_a_nested_context_calls_the_prefixed_api_method()
    {
        var run = RunOData(withPackage: true, TwoNestedContexts);
        run.Problems.Should().BeEmpty();
        run.Generated.Should().ContainSingle(g => g.Contains("global::Shop.A_DbApi.AddA_DbApi(services);", StringComparison.Ordinal));
        run.Generated.Should().ContainSingle(g => g.Contains("global::Shop.B_DbApi.AddB_DbApi(services);", StringComparison.Ordinal));
    }

    [Fact]
    public void Generated_file_is_named_after_the_context()
    {
        var run = RunOData(withPackage: true, Model);
        run.Driver.GetRunResult().GeneratedTrees.Should().ContainSingle()
            .Which.FilePath.Should().EndWith("Shop.ShopContextOData.g.cs");
    }

    [Fact]
    public void Navigations_are_not_properties()
    {
        var text = RunOData(withPackage: true, Model).Single;
        text.Should().NotContain("ODataProperty<global::Shop.Product, global::Shop.Category>");
        text.Should().NotContain("ODataProperty<global::Shop.Category, global::System.Collections.Generic.List<global::Shop.Product>>");
    }

    [Fact]
    public void Read_only_and_init_properties_get_no_setter()
    {
        var run = RunOData(withPackage: true, Model.Replace(
            "public bool Discontinued { get; set; }",
            "public bool Discontinued { get; init; } public string Label => Name; public int Stock { get; private set; } public int Rank { get; internal set; }"));
        run.Problems.Should().BeEmpty();
        var text = run.Single;
        text.Should().Contain("ODataProperty<global::Shop.Product, bool>(\"Discontinued\", static e => e.Discontinued, static e => e.Discontinued, null)");
        text.Should().Contain("ODataProperty<global::Shop.Product, string>(\"Label\", static e => e.Label, static e => e.Label, null)");
        text.Should().Contain("ODataProperty<global::Shop.Product, int>(\"Stock\", static e => e.Stock, static e => e.Stock, null)");
        text.Should().Contain("ODataProperty<global::Shop.Product, int>(\"Rank\", static e => e.Rank, static e => e.Rank, null)");
        text.Should().Contain("ODataProperty<global::Shop.Product, double>(\"Price\", static e => e.Price, static e => e.Price, static (e, v) => e.Price = v)");
    }

    [Fact]
    public void Members_that_cannot_be_described_are_skipped()
    {
        var run = RunOData(withPackage: true, Model.Replace(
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
            """));
        run.Problems.Should().BeEmpty();
        var block = ODataEntityBlock(run.Single, "Product");
        block.Should().NotContainAny("\"Shared\"", "\"this[]\"", "\"Item\"", "\"Hidden\"", "\"WriteOnly\"", "\"Protected\"", "\"Bytes\"", "\"ByRef\"", "ITenantOwned");
        block.Should().Contain("\"TenantId\"");
    }

    [Fact]
    public void Properties_keep_declaration_order_with_inherited_ones_first()
    {
        var run = RunOData(withPackage: true, Zoo);
        run.Problems.Should().BeEmpty();
        var block = ODataEntityBlock(run.Single, "Dog");
        block.IndexOf("\"Id\"", StringComparison.Ordinal).Should().BeLessThan(block.IndexOf("\"Dangerous\"", StringComparison.Ordinal));
        block.Should().Contain("ODataProperty<global::Zoo.Dog, int>(\"Id\"");
    }

    [Fact]
    public void Hidden_property_is_described_once_with_the_derived_type()
    {
        var run = RunOData(withPackage: true, Zoo.Replace(
            "public class Dog : Animal { public bool Dangerous { get; set; } }",
            "public class Dog : Animal { public bool Dangerous { get; set; } public new long Id { get; set; } }"));
        run.Problems.Should().BeEmpty();
        var block = ODataEntityBlock(run.Single, "Dog");
        block.Should().Contain("ODataProperty<global::Zoo.Dog, long>(\"Id\"");
        block.Split("(\"Id\"").Should().HaveCount(2);
    }

    [Fact]
    public void Non_public_hider_hides_the_public_member_it_hides()
    {
        var run = RunOData(withPackage: true, Zoo
            .Replace("public class Animal { public int Id { get; set; } }", "public class Animal { public int Id { get; set; } public string Name { get; set; } = \"\"; public Animal? Mother { get; set; } }")
            .Replace("public class Dog : Animal { public bool Dangerous { get; set; } }", "public class Dog : Animal { public bool Dangerous { get; set; } internal new int Name { get; set; } internal new Dog? Mother { get; set; } }"));
        run.Problems.Should().BeEmpty();
        var animal = ODataEntityBlock(run.Single, "Animal");
        animal.Should().Contain("(\"Name\"").And.Contain("ODataReference<global::Zoo.Animal, global::Zoo.Animal>(\"Mother\"");
        var dog = ODataEntityBlock(run.Single, "Dog");
        dog.Should().NotContain("\"Name\"").And.NotContain("\"Mother\"");
    }

    [Fact]
    public void Nullable_and_keyword_named_properties_compile()
    {
        var run = RunOData(withPackage: true, Model.Replace(
            "public bool Discontinued { get; set; }",
            "public bool Discontinued { get; set; } public int? Stock { get; set; } public string? Note { get; set; } public int @class { get; set; } public (int A, string B) Pair { get; set; }"));
        run.Problems.Should().BeEmpty();
        var text = run.Single;
        text.Should().Contain("ODataProperty<global::Shop.Product, int?>(\"Stock\"");
        text.Should().Contain("ODataProperty<global::Shop.Product, string?>(\"Note\"");
        text.Should().Contain("(\"class\", static e => e.@class, static e => e.@class, static (e, v) => e.@class = v)");
        text.Should().Contain("ODataProperty<global::Shop.Product, (int A, string B)>(\"Pair\"");
    }

    [Fact]
    public void Obsolete_members_compile_without_warnings()
    {
        var run = RunOData(withPackage: true, Model.Replace(
            "public bool Discontinued { get; set; }",
            "public bool Discontinued { get; set; } [System.Obsolete] public bool Older { get; set; } [System.Obsolete(\"gone\")] public int Old { get; set; } [System.Obsolete(\"gone\", true)] public int Gone { get; set; }"));
        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("\"Old\"").And.Contain("\"Older\"").And.NotContain("\"Gone\"");
    }

    [Fact]
    public void Entity_without_a_parameterless_constructor_cannot_be_created()
    {
        var run = RunOData(withPackage: true, Model.Replace(
            "public class Category\n    {",
            "public class Category\n    {\n        public Category(string name) => Name = name;"));
        run.Problems.Should().BeEmpty();
        var block = ODataEntityBlock(run.Single, "Category");
        block.Should().Contain("\n    null, // Not creatable over OData: the type has no accessible parameterless constructor.\n");
        ODataEntityBlock(run.Single, "Product").Should().Contain("static () => new global::Shop.Product()");
    }

    [Fact]
    public void Entity_with_a_protected_constructor_or_required_members_cannot_be_created()
    {
        var run = RunOData(withPackage: true, Model
            .Replace("public class Category\n    {", "public class Category\n    {\n        protected Category() { }")
            .Replace("public string Name { get; set; } = \"\";\n        public double", "public required string Name { get; set; }\n        public double"));
        run.Problems.Should().BeEmpty();
        ODataEntityBlock(run.Single, "Category").Should().Contain("null, // Not creatable over OData: the type has no accessible parameterless constructor.");
        ODataEntityBlock(run.Single, "Product").Should().Contain("null, // Not creatable over OData: the type has required members.");
    }

    [Fact]
    public void Constructor_that_sets_required_members_can_create()
    {
        var run = RunOData(withPackage: true, Model.Replace(
            "public string Name { get; set; } = \"\";\n        public double",
            "[System.Diagnostics.CodeAnalysis.SetsRequiredMembers] public Product() { Name = \"\"; }\n        public required string Name { get; set; }\n        public double"));
        run.Problems.Should().BeEmpty();
        ODataEntityBlock(run.Single, "Product").Should().Contain("static () => new global::Shop.Product()");
    }

    [Fact]
    public void Abstract_entity_cannot_be_created()
    {
        var run = RunOData(withPackage: true, Zoo.Replace("public class Animal", "public abstract class Animal"));
        run.Problems.Should().BeEmpty();
        ODataEntityBlock(run.Single, "Animal").Should().Contain("null, // Not creatable over OData: the type is abstract.");
    }

    [Fact]
    public void Emits_typed_Add_for_caller_context_values()
    {
        var run = RunOData(withPackage: true, Model, "namespace Shop { " + Tenant + " public sealed record Region(int Id); " + Caller("TenantContext", "Tenant") + Caller("RegionContext", "Region", optional: true) + Caller("Other", "Tenant") + " }");
        run.Problems.Should().BeEmpty();
        var text = run.Single;
        text.Should().Contain("public static global::LittleMonkeyGene.ODataCallerValues<global::Shop.ShopContext> Add(this global::LittleMonkeyGene.ODataCallerValues<global::Shop.ShopContext> values, global::Shop.Tenant value)");
        text.Should().Contain("=> values.With<global::Shop.Tenant>(value);");
        text.Should().Contain("Add(this global::LittleMonkeyGene.ODataCallerValues<global::Shop.ShopContext> values, global::Shop.Region value)");
        text.Split("global::Shop.Tenant value)").Should().HaveCount(2);
    }

    [Fact]
    public void Add_call_binds_to_the_generated_overload()
    {
        var run = RunOData(withPackage: true, Model, "namespace Shop { " + Tenant + Caller("TenantContext", "Tenant") + " public static class Host { public static void Use(ODataCallerValues<ShopContext> values) => values.Add(new Tenant(1)); } }");
        run.Problems.Should().BeEmpty();
        AddTargets(run).Should().Equal("Shop.ShopContextOData");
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
                    public static void Use(ODataCallerValues<ShopContext> shop, ODataCallerValues<OtherContext> other)
                    {
                        shop.Add(new Tenant(1));
                        other.Add(new Tenant(2));
                    }
                }
            }

            """;
        var run = RunOData(withPackage: true, Model, Other, "namespace Shop { " + Tenant + Caller("TenantContext", "Tenant") + " }");
        run.Problems.Should().BeEmpty();
        run.Generated.Should().HaveCount(2);
        AddTargets(run).Should().Equal("Shop.ShopContextOData", "Shop.OtherContextOData");
    }

    [Fact]
    public void No_Add_for_principals()
    {
        var run = RunOData(withPackage: true, Model, "namespace Shop { public sealed class MyPrincipal : System.Security.Claims.ClaimsPrincipal { } " + Caller("PrincipalContext", "System.Security.Claims.ClaimsPrincipal") + Caller("MineContext", "MyPrincipal") + " }");
        run.Problems.Should().BeEmpty();
        run.Single.Should().NotContain(" Add(this");
    }

    [Fact]
    public void Non_public_value_type_or_context_gives_internal_Add()
    {
        var run = RunOData(withPackage: true, Model, "namespace Shop { internal sealed record Secret(int Id); " + Caller("SecretContext", "Secret", access: "internal") + " }");
        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("internal static global::LittleMonkeyGene.ODataCallerValues<global::Shop.ShopContext> Add(this global::LittleMonkeyGene.ODataCallerValues<global::Shop.ShopContext> values, global::Shop.Secret value)");

        var hidden = RunOData(withPackage: true, Model.Replace("public class ShopContext", "internal class ShopContext"), "namespace Shop { " + Tenant + Caller("TenantContext", "Tenant") + " }");
        hidden.Problems.Should().BeEmpty();
        hidden.Single.Should().Contain("internal static partial class ShopContextOData");
        hidden.Single.Should().Contain("internal static global::LittleMonkeyGene.ODataCallerValues<global::Shop.ShopContext> Add(");
    }

    [Fact]
    public void Generic_value_type_gets_valid_doc_comment()
    {
        var run = RunODataDiagnosingDocumentation(Model, "namespace Shop { public sealed class ListContext : ICallerContext<IReadOnlyList<int>> { public ValueTask Apply(IReadOnlyList<int> value, System.Threading.CancellationToken cancellationToken) => default; } }");
        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("<c>global::System.Collections.Generic.IReadOnlyList&lt;int&gt;</c>");
    }

    [Fact]
    public void Documentation_of_the_generated_class_is_valid()
        => RunODataDiagnosingDocumentation(Model).Problems.Should().BeEmpty();

    [Fact]
    public void Context_in_the_global_namespace_compiles()
    {
        var run = RunOData(withPackage: true, """
            public class Item { public int Id { get; set; } }
            public class Empty { }

            [ApiContext]
            internal class GlobalContext : DbContext
            {
                public DbSet<Item> Items => Set<Item>();
                public DbSet<Empty> Empties => Set<Empty>();
            }
            """);
        run.Problems.Should().BeEmpty();
        run.Single.Should().Contain("static () => new global::Empty(),\n                        [],\n                        []),");
        run.Driver.GetRunResult().GeneratedTrees.Should().ContainSingle().Which.FilePath.Should().EndWith("GlobalContextOData.g.cs");
        run.Single.Should().NotContain("namespace");
    }

    [Fact]
    public void Generic_context_produces_no_output()
        => RunOData(withPackage: true, Model.Replace("public class ShopContext : DbContext", "public class ShopContext<T> : DbContext").Replace("DbContextOptions<ShopContext>", "DbContextOptions<ShopContext<T>>"))
            .Generated.Should().BeEmpty();

    [Fact]
    public void Unrelated_edit_does_not_rerun_emission()
    {
        var first = RunOData(withPackage: true, Model);
        var edited = first.Output
            .RemoveSyntaxTrees(first.Output.SyntaxTrees.Skip(1))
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
    public void Entity_property_added_in_another_tree_updates_the_descriptors()
    {
        const string Entity = "namespace Shop { public class Widget { public int Id { get; set; } } }";
        const string Context = "namespace Shop { [ApiContext] public class WidgetContext : DbContext { public WidgetContext(DbContextOptions<WidgetContext> options) : base(options) { } public DbSet<Widget> Widgets => Set<Widget>(); } }";
        var first = RunOData(withPackage: true, Entity, Context);
        first.Single.Should().NotContain("\"Colour\"");

        var (generated, _) = Rerun(first, 0, text => text.Replace("public int Id { get; set; }", "public int Id { get; set; } public string Colour { get; set; } = \"\";"));

        generated.Should().ContainSingle().Which.Should().Contain("\"Colour\"");
    }

    [Fact]
    public void Same_named_contexts_nested_in_different_types_get_distinct_names()
    {
        var run = RunOData(withPackage: true, TwoNestedContexts);
        run.Problems.Should().BeEmpty();
        run.Driver.GetRunResult().GeneratedTrees.Select(t => Path.GetFileName(t.FilePath))
            .Should().BeEquivalentTo("Shop.A_DbOData.g.cs", "Shop.B_DbOData.g.cs");
        run.Generated.Should().ContainSingle(g => g.Contains("public static partial class A_DbOData", StringComparison.Ordinal) && g.Contains("AddA_DbOData(", StringComparison.Ordinal));
        run.Generated.Should().ContainSingle(g => g.Contains("public static partial class B_DbOData", StringComparison.Ordinal) && g.Contains("AddB_DbOData(", StringComparison.Ordinal));
    }

    [Fact]
    public void Context_generated_code_cannot_name_produces_no_output()
        => RunOData(withPackage: true, "namespace Shop { public class Thing { public int Id { get; set; } } public class Outer { [ApiContext] private class Db : DbContext { public DbSet<Thing> Things => Set<Thing>(); } } }")
            .Generated.Should().BeEmpty();

    [Fact]
    public void Snapshot_of_one_entity()
    {
        var block = ODataEntityBlock(RunOData(withPackage: true, Model).Single, "Category");
        block.Should().Be("""
            new global::LittleMonkeyGene.ODataEntitySet<global::Shop.Category>(
                "Categories",
                static () => new global::Shop.Category(),
                [
                    new global::LittleMonkeyGene.ODataProperty<global::Shop.Category, int>("Id", static e => e.Id, static e => e.Id, static (e, v) => e.Id = v),
                    new global::LittleMonkeyGene.ODataProperty<global::Shop.Category, string>("Name", static e => e.Name, static e => e.Name, static (e, v) => e.Name = v),
                ],
                [
                    new global::LittleMonkeyGene.ODataCollection<global::Shop.Category, global::Shop.Product>("Products", static e => e.Products),
                ]),
            """.Replace("\r\n", "\n"));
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

    private static string Caller(string name, string value, string access = "public", bool optional = false)
        => $"{(optional ? "[OptionalCallerContext] " : string.Empty)}{access} sealed class {name} : ICallerContext<{value}> {{ public ValueTask Apply({value} value, System.Threading.CancellationToken cancellationToken) => default; }} ";

    /// <summary>
    /// Returns the entity set descriptor of one entity type, from its first line to its closing <c>]),</c>, with the
    /// indentation of its first line removed from every line.
    /// </summary>
    private static string ODataEntityBlock(string generated, string entity)
    {
        var start = generated.IndexOf($"ODataEntitySet<global::{(entity is "Dog" or "Animal" ? "Zoo" : "Shop")}.{entity}>(", StringComparison.Ordinal);
        (start >= 0).Should().BeTrue($"No entity set of '{entity}' in:\n{generated}");
        start = generated.LastIndexOf('\n', start) + 1;
        var end = generated.IndexOf("]),\n", start, StringComparison.Ordinal) + "]),".Length;
        var lines = generated[start..end].Split('\n');
        var indent = lines[0].Length - lines[0].TrimStart().Length;
        return string.Join("\n", lines.Select(l => l.Length >= indent ? l[indent..] : l.TrimStart()));
    }
}
