using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using static LittleMonkeyGene.Generators.Tests.GeneratorHarness;

namespace LittleMonkeyGene.Generators.Tests;

/// <summary>
/// The generator's <c>Add{Context}OData</c>, emitted when the compilation references the OData package. The
/// entity table it relies on is tested in <see cref="ApiGeneratorTests"/>.
/// </summary>
public class ODataGeneratorTests
{
    [Fact]
    public void Emits_no_OData_registration_without_the_OData_assembly()
    {
        var run = RunOData(withPackage: false, Model);
        run.Problems.Should().BeEmpty();
        run.Generated.Should().NotBeEmpty("the generator still emits the API");
        run.Generated.Should().NotContain(g => g.Contains("AddShopContextOData", StringComparison.Ordinal));
        ODataTrees(run).Should().BeEmpty();
    }

    [Fact]
    public void Emits_no_registration_without_a_marked_context()
    {
        var run = RunOData(withPackage: true, Model.Replace("[ApiContext]", string.Empty));
        ODataTrees(run).Should().BeEmpty();
        run.Generated.Should().ContainSingle("only the hooks attribute is written").Which.Should().Contain("LittleMonkeyGeneHooks(");
    }

    [Fact]
    public void Emits_the_registration_for_the_harness_model()
    {
        var run = RunOData(withPackage: true, Model);
        run.Problems.Should().BeEmpty();
        var text = ODataSource(run);
        text.Should().Contain("public static partial class ShopContextOData");
        text.Should().Contain("public static global::Microsoft.Extensions.DependencyInjection.IServiceCollection AddShopContextOData(this global::Microsoft.Extensions.DependencyInjection.IServiceCollection services)");
        text.Should().Contain("return global::LittleMonkeyGene.ODataServiceCollectionExtensions.AddOData<global::Shop.ShopContext>(services);");
    }

    [Fact]
    public void Add_method_registers_the_api_first()
    {
        var text = ODataSource(RunOData(withPackage: true, Model));
        text.Should().Contain("global::Shop.ShopContextApi.AddShopContextApi(services);");
        text.IndexOf("AddShopContextApi(services);", StringComparison.Ordinal)
            .Should().BeLessThan(text.IndexOf("AddOData<", StringComparison.Ordinal));
    }

    [Fact]
    public void Generated_code_compiles_when_the_host_calls_only_the_adapter_method()
        => RunOData(withPackage: true, Model, "namespace Shop { static class Host { static void Configure(Microsoft.Extensions.DependencyInjection.IServiceCollection s) => s.AddShopContextOData(); } }")
            .Problems.Should().BeEmpty();

    [Fact]
    public void Add_method_of_a_nested_context_calls_the_prefixed_api_method()
    {
        var run = RunOData(withPackage: true, TwoNestedContexts);
        run.Problems.Should().BeEmpty();
        var odata = ODataTrees(run).Select(t => t.GetText(TestContext.Current.CancellationToken).ToString()).ToArray();
        odata.Should().ContainSingle(g => g.Contains("global::Shop.A_DbApi.AddA_DbApi(services);", StringComparison.Ordinal));
        odata.Should().ContainSingle(g => g.Contains("global::Shop.B_DbApi.AddB_DbApi(services);", StringComparison.Ordinal));
    }

    [Fact]
    public void Generated_file_is_named_after_the_context()
        => ODataTrees(RunOData(withPackage: true, Model)).Should().ContainSingle()
            .Which.FilePath.Should().EndWith("Shop.ShopContextOData.g.cs");

    [Fact]
    public void Internal_context_gets_an_internal_class()
    {
        var run = RunOData(withPackage: true, Model.Replace("public class ShopContext", "internal class ShopContext"));
        run.Problems.Should().BeEmpty();
        ODataSource(run).Should().Contain("internal static partial class ShopContextOData");
    }

    [Fact]
    public void Documentation_of_the_generated_class_is_valid()
    {
        var run = RunODataDiagnosingDocumentation(Model);
        run.Problems.Should().BeEmpty();
        ODataSource(run).Should().Contain(
            "/// Registers the OData adapter for <see cref=\"global::Shop.ShopContext\"/> with the descriptor table that <c>AddShopContextApi</c> registers,");
    }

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
        ODataTrees(run).Should().ContainSingle().Which.FilePath.Should().EndWith("GlobalContextOData.g.cs");
        ODataSource(run).Should().NotContain("namespace");
    }

    [Fact]
    public void Generic_context_produces_no_output()
        => ODataTrees(RunOData(withPackage: true, Model.Replace("public class ShopContext : DbContext", "public class ShopContext<T> : DbContext").Replace("DbContextOptions<ShopContext>", "DbContextOptions<ShopContext<T>>")))
            .Should().BeEmpty();

    [Fact]
    public void Unrelated_edit_does_not_rerun_emission()
    {
        var first = RunOData(withPackage: true, Model);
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
    public void An_entity_property_edit_leaves_the_adapter_output_cached()
    {
        var first = RunOData(withPackage: true, Model);

        AssertEntityPropertyEditLeavesAdapterOutputCached(first);
    }

    [Fact]
    public void Same_named_contexts_nested_in_different_types_get_distinct_names()
    {
        var run = RunOData(withPackage: true, TwoNestedContexts);
        run.Problems.Should().BeEmpty();
        ODataTrees(run).Select(t => Path.GetFileName(t.FilePath))
            .Should().BeEquivalentTo("Shop.A_DbOData.g.cs", "Shop.B_DbOData.g.cs");
        run.Generated.Should().ContainSingle(g => g.Contains("public static partial class A_DbOData", StringComparison.Ordinal) && g.Contains("AddA_DbOData(", StringComparison.Ordinal));
        run.Generated.Should().ContainSingle(g => g.Contains("public static partial class B_DbOData", StringComparison.Ordinal) && g.Contains("AddB_DbOData(", StringComparison.Ordinal));
    }

    [Fact]
    public void Context_generated_code_cannot_name_produces_no_output()
        => ODataTrees(RunOData(withPackage: true, "namespace Shop { public class Thing { public int Id { get; set; } } public class Outer { [ApiContext] private class Db : DbContext { public DbSet<Thing> Things => Set<Thing>(); } } }"))
            .Should().BeEmpty();

    [Fact]
    public void The_adapter_registrations_of_an_api_class_are_in_its_namespace()
    {
        var data = BuildLibrary("Data", generate: false, [], InventoryData);

        var run = RunWithBothAdaptersAndReferences([data.Reference], InventoryApi);

        run.Problems.Should().BeEmpty();
        const string Call = "global::Contoso.Api.InventoryContextApi.AddInventoryContextApi(services);";
        var trees = run.Driver.GetRunResult().GeneratedTrees.ToDictionary(t => Path.GetFileName(t.FilePath), t => t.GetText(TestContext.Current.CancellationToken).ToString());
        trees.Should().ContainKey("Contoso.Api.InventoryContextOData.g.cs").WhoseValue.Should().Contain("namespace Contoso.Api").And.Contain(Call);
        trees.Should().ContainKey("Contoso.Api.InventoryContextGraphQL.g.cs").WhoseValue.Should().Contain("namespace Contoso.Api").And.Contain(Call);
    }

    /// <summary>
    /// Returns the generated trees that hold an OData registration; the generator writes the API's own file too.
    /// </summary>
    private static SyntaxTree[] ODataTrees(GeneratorRun run)
        => [.. run.Driver.GetRunResult().GeneratedTrees.Where(t => t.FilePath.EndsWith("OData.g.cs", StringComparison.Ordinal))];

    /// <summary>
    /// Returns the text of the one generated OData registration.
    /// </summary>
    private static string ODataSource(GeneratorRun run)
        => ODataTrees(run).Should().ContainSingle().Subject.GetText(TestContext.Current.CancellationToken).ToString();
}
