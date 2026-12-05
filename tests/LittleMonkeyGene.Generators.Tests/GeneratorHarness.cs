using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace LittleMonkeyGene.Generators.Tests;

/// <summary>
/// Runs the generator over source text the way the compiler would.
/// </summary>
internal static class GeneratorHarness
{
    internal const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.Linq.Expressions;
        using System.Threading.Tasks;
        using LittleMonkeyGene;
        using Microsoft.EntityFrameworkCore;

        """;

    internal const string Model = """
        namespace Shop
        {
            public interface ITenantOwned { int TenantId { get; } }
            public interface ICurrentTenant { int Id { get; } }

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

            [ApiContext]
            public class ShopContext : DbContext
            {
                public ShopContext(DbContextOptions<ShopContext> options) : base(options) { }
                public DbSet<Category> Categories => Set<Category>();
                public DbSet<Product> Products => Set<Product>();
            }

            public sealed class TenantFilter : IFilter<ITenantOwned>
            {
                private readonly ICurrentTenant tenant;
                public TenantFilter(ICurrentTenant tenant) => this.tenant = tenant;
                public Expression<Func<ITenantOwned, bool>> Filter(ReadContext context) => e => e.TenantId == tenant.Id;
            }

            public sealed class ActiveOnlyFilter : IFilter<Product>, IScoped<Product>
            {
                public static void Scope(FilterScope<Product> scope) => scope.AtRoot();
                public Expression<Func<Product, bool>> Filter(ReadContext context) => p => !p.Discontinued;
            }
        }

        """;

    internal const string Zoo = """
        namespace Zoo
        {
            public class Animal { public int Id { get; set; } }
            public class Dog : Animal { public bool Dangerous { get; set; } }

            [ApiContext]
            public class ZooContext : DbContext
            {
                public ZooContext(DbContextOptions<ZooContext> options) : base(options) { }
                public DbSet<Animal> Animals => Set<Animal>();
                public DbSet<Dog> Dogs => Set<Dog>();
            }
        }

        """;

    /// <summary>
    /// Two marked contexts of the same name, nested in different types of one namespace.
    /// </summary>
    internal const string TwoNestedContexts = """
        namespace Shop
        {
            public class Thing { public int Id { get; set; } }

            public static class A
            {
                [ApiContext]
                public class Db : DbContext
                {
                    public Db(DbContextOptions<Db> options) : base(options) { }
                    public DbSet<Thing> Things => Set<Thing>();
                }
            }

            public static class B
            {
                [ApiContext]
                public class Db : DbContext
                {
                    public Db(DbContextOptions<Db> options) : base(options) { }
                    public DbSet<Thing> Things => Set<Thing>();
                }
            }
        }

        """;

    // The OData and GraphQL packages are referenced by the test project but not by the harness's compilations, so
    // that a compilation without them can be tested; RunOData and RunGraphQL add them.
    private static readonly string ODataAssembly = typeof(ODataServiceCollectionExtensions).Assembly.Location;
    private static readonly string GraphQLAssembly = typeof(GraphQLEntitySet).Assembly.Location;

    private static readonly ImmutableArray<MetadataReference> References =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(path => !string.Equals(Path.GetFileName(path), Path.GetFileName(ODataAssembly), StringComparison.OrdinalIgnoreCase)
                && !string.Equals(Path.GetFileName(path), Path.GetFileName(GraphQLAssembly), StringComparison.OrdinalIgnoreCase))
            .Select(path => MetadataReference.CreateFromFile(path)),
    ];

    internal static CSharpCompilation Compile(params string[] sources)
        => CSharpCompilation.Create(
            "Sample",
            sources.Select(s => CSharpSyntaxTree.ParseText(Usings + s, cancellationToken: TestContext.Current.CancellationToken)),
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

    internal static GeneratorRun Run(params string[] sources)
        => Run(null, sources);

    /// <summary>
    /// Runs the Core generator, with or without the OData package referenced; with it, the Core generator also emits
    /// the OData registration.
    /// </summary>
    internal static GeneratorRun RunOData(bool withPackage, params string[] sources)
        => RunOData(withPackage, null, sources);

    /// <summary>
    /// Runs the Core generator with the OData package referenced and documentation comments of the generated files
    /// diagnosed.
    /// </summary>
    internal static GeneratorRun RunODataDiagnosingDocumentation(params string[] sources)
        => RunOData(true, new CSharpParseOptions(documentationMode: DocumentationMode.Diagnose), sources);

    /// <summary>
    /// Runs the GraphQL generator, with or without the GraphQL package referenced; with documentation comments of the
    /// generated files diagnosed if asked.
    /// </summary>
    internal static GeneratorRun RunGraphQL(bool withPackage, bool diagnoseDocumentation, params string[] sources)
    {
        var compilation = Compile(sources);
        if (withPackage)
        {
            compilation = compilation.AddReferences(MetadataReference.CreateFromFile(GraphQLAssembly));
        }

        var parseOptions = diagnoseDocumentation ? new CSharpParseOptions(documentationMode: DocumentationMode.Diagnose) : null;
        return Run([new GraphQL.Generators.GraphQLGenerator()], parseOptions, WithApiGenerated(compilation, parseOptions));
    }

    /// <summary>
    /// Runs the generator with documentation comments of the generated files diagnosed, the way a consumer that
    /// generates documentation sees them.
    /// </summary>
    internal static GeneratorRun RunDiagnosingDocumentation(params string[] sources)
        => Run(new CSharpParseOptions(documentationMode: DocumentationMode.Diagnose), sources);

    /// <summary>
    /// Runs the analyzers and returns their diagnostics as "ID:reported text".
    /// </summary>
    internal static async Task<string[]> Analyze(params string[] sources)
        =>
        [
            .. (await AnalyzeDiagnostics(sources))
                .Select(d => $"{d.Id}:{d.Location.SourceTree!.GetText().ToString(d.Location.SourceSpan)}"),
        ];

    /// <summary>
    /// Runs the analyzers and returns their diagnostics ordered by ID and position.
    /// </summary>
    internal static async Task<Diagnostic[]> AnalyzeDiagnostics(params string[] sources)
    {
        CSharpGeneratorDriver.Create([new ApiGenerator().AsSourceGenerator()])
            .RunGeneratorsAndUpdateCompilation(Compile(sources), out var generated, out var generatorDiagnostics, TestContext.Current.CancellationToken);

        // Every analyzer test must run against code that compiles, or a silent result proves nothing.
        var errors = generatorDiagnostics.Concat(generated.GetDiagnostics(TestContext.Current.CancellationToken))
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.ToString())
            .ToArray();
        errors.Should().BeEmpty("the analyzed source must compile");
        var compilation = generated.WithAnalyzers(
            [new Analyzers.HookClassAnalyzer(), new Analyzers.CallerContextAnalyzer(), new Analyzers.CallerChainAnalyzer(), new Analyzers.ScopeAnalyzer(), new Analyzers.RestierNameAnalyzer()]);
        var diagnostics = await compilation.GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
        return
        [
            .. diagnostics
                .OrderBy(d => d.Id, StringComparer.Ordinal)
                .ThenBy(d => d.Location.SourceSpan.Start),
        ];
    }

    /// <summary>
    /// Runs the driver of an earlier run again after replacing the source of one of its trees, and returns the
    /// generated text and the reasons of the tracked output steps.
    /// </summary>
    internal static (string[] Generated, IncrementalStepRunReason[] Reasons) Rerun(GeneratorRun first, int tree, Func<string, string> edit)
    {
        // The output compilation holds the generated trees too; the edit applies to the input trees only.
        // After WithApiGenerated the Core generator's output is an input tree and is not regenerated on the edit, so a rerun test must not change what the Core generator emits.
        var inputs = first.Output.SyntaxTrees.Take(first.Output.SyntaxTrees.Count() - first.Generated.Count).ToArray();
        var old = inputs[tree];
        var text = edit(old.GetText(TestContext.Current.CancellationToken).ToString());
        text.Should().NotBe(old.GetText(TestContext.Current.CancellationToken).ToString(), "the edit must change the tree");
        var edited = first.Output
            .RemoveSyntaxTrees(first.Output.SyntaxTrees.Skip(inputs.Length))
            .ReplaceSyntaxTree(old, CSharpSyntaxTree.ParseText(text, (CSharpParseOptions)old.Options, cancellationToken: TestContext.Current.CancellationToken));
        var result = first.Driver.RunGenerators(edited, TestContext.Current.CancellationToken).GetRunResult();
        return (
            [.. result.GeneratedTrees.Select(t => t.GetText(TestContext.Current.CancellationToken).ToString())],
            [.. result.Results.Single().TrackedOutputSteps.SelectMany(step => step.Value).SelectMany(step => step.Outputs).Select(output => output.Reason)]);
    }

    /// <summary>
    /// Returns the statement that registers one entity set in the hook table, so that a test can assert what is inside
    /// it. The marker names the hook table's lambda, because the entity table names the same sets.
    /// </summary>
    internal static string EntityBlock(string generated, string setName)
    {
        var marker = $">(\"{setName}\", static entity =>";
        var start = generated.IndexOf(marker, StringComparison.Ordinal);
        (start >= 0).Should().BeTrue($"No entity set '{setName}' in:\n{generated}");
        start = generated.LastIndexOf("builder.Entity<", start, StringComparison.Ordinal);
        var end = generated.IndexOf(");\n", start, StringComparison.Ordinal);
        return generated[start..end];
    }

    /// <summary>
    /// Returns the entry of one entity set in the generated entity table, so that a test can assert what is inside it.
    /// </summary>
    internal static string TableEntityBlock(string generated, string setName)
    {
        var table = generated.IndexOf("EntityTable<", StringComparison.Ordinal);
        (table >= 0).Should().BeTrue($"No entity table in:\n{generated}");
        var marker = $">(\n                    \"{setName}\",\n";
        var start = generated.IndexOf(marker, table, StringComparison.Ordinal);
        (start >= 0).Should().BeTrue($"No entity set '{setName}' in the table of:\n{generated}");
        start = generated.LastIndexOf("new global::LittleMonkeyGene.EntitySetEntry<", start, StringComparison.Ordinal);
        var end = generated.IndexOf("]),\n", start, StringComparison.Ordinal);
        return generated[start..end];
    }

    /// <summary>
    /// Compiles the output of a run and loads it into a collectible load context of its own, so that a test can run
    /// the generated code. The library's own assemblies resolve to those the test already loaded.
    /// </summary>
    internal static System.Reflection.Assembly Load(GeneratorRun run)
    {
        using var stream = new MemoryStream();
        var emitted = run.Output.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        emitted.Success.Should().BeTrue(string.Join("\n", emitted.Diagnostics));
        stream.Position = 0;
        return new System.Runtime.Loader.AssemblyLoadContext("Generated", isCollectible: true).LoadFromStream(stream);
    }

    private static GeneratorRun RunOData(bool withPackage, CSharpParseOptions? parseOptions, string[] sources)
    {
        var compilation = Compile(sources);
        if (withPackage)
        {
            compilation = compilation.AddReferences(MetadataReference.CreateFromFile(ODataAssembly));
        }

        return Run([new ApiGenerator()], parseOptions, compilation);
    }

    /// <summary>
    /// Adds the Core generator's output to a compilation. An adapter package brings the Core package, whose generator
    /// runs beside the adapter's and writes the <c>Add{Context}Api</c> that the adapter's generated code calls. It runs
    /// first, in a driver of its own, so that the adapter's run (its driver, <see cref="GeneratorRun.Generated"/>) holds
    /// only the adapter's output while the compilation it reports problems for holds both.
    /// </summary>
    private static CSharpCompilation WithApiGenerated(CSharpCompilation compilation, CSharpParseOptions? parseOptions)
    {
        CSharpGeneratorDriver.Create([new ApiGenerator().AsSourceGenerator()], parseOptions: parseOptions)
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out _, TestContext.Current.CancellationToken);
        return (CSharpCompilation)output;
    }

    private static GeneratorRun Run(CSharpParseOptions? parseOptions, string[] sources)
        => Run([new ApiGenerator()], parseOptions, Compile(sources));

    private static GeneratorRun Run(IIncrementalGenerator[] generators, CSharpParseOptions? parseOptions, CSharpCompilation compilation)
    {
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [.. generators.Select(g => g.AsSourceGenerator())],
            parseOptions: parseOptions,
            driverOptions: new GeneratorDriverOptions(default, trackIncrementalGeneratorSteps: true));
        driver = driver.RunGeneratorsAndUpdateCompilation(
            compilation,
            out var output,
            out _,
            TestContext.Current.CancellationToken);
        var generated = driver.GetRunResult().GeneratedTrees
            .Select(t => t.GetText(TestContext.Current.CancellationToken).ToString())
            .ToArray();
        var problems = output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(d => d.Severity >= DiagnosticSeverity.Warning)
            .Select(d => d.ToString())
            .ToArray();
        return new GeneratorRun(generated, problems, driver, output);
    }
}
