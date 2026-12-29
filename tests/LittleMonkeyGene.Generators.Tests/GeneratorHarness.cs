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
    /// Two marked contexts in the global namespace that both expose <c>Supplier</c>: <c>ShopContext</c> with
    /// <c>Product</c> and <c>ZooContext</c> with <c>Animal</c>. Every entity is <c>ITenantOwned</c>.
    /// </summary>
    internal const string SharedSupplier = """
        public interface ITenantOwned { int TenantId { get; } }
        public class Supplier : ITenantOwned { public int Id { get; set; } public int TenantId { get; set; } }
        public class Product : ITenantOwned { public int Id { get; set; } public int TenantId { get; set; } }
        public class Animal : ITenantOwned { public int Id { get; set; } public int TenantId { get; set; } }

        [ApiContext]
        public class ShopContext : DbContext
        {
            public ShopContext(DbContextOptions<ShopContext> options) : base(options) { }
            public DbSet<Product> Products => Set<Product>();
            public DbSet<Supplier> Suppliers => Set<Supplier>();
        }

        [ApiContext]
        public class ZooContext : DbContext
        {
            public ZooContext(DbContextOptions<ZooContext> options) : base(options) { }
            public DbSet<Animal> Animals => Set<Animal>();
            public DbSet<Supplier> Suppliers => Set<Supplier>();
        }

        """;

    /// <summary>
    /// The internal set of <see cref="InventoryData"/>, which another assembly sees only through <c>InternalsVisibleTo</c>.
    /// </summary>
    internal const string InventorySecrets = "internal DbSet<Secret> Secrets => Set<Secret>();";

    /// <summary>
    /// A data model that does not use LittleMonkeyGene, for the API-class form: built as a library of its own and
    /// declared by <see cref="InventoryApi"/>.
    /// </summary>
    internal const string InventoryData = """
        namespace Contoso.Data
        {
            public class Item { public int Id { get; set; } public string Name { get; set; } = ""; }
            public class Warehouse { public int Id { get; set; } public List<Item> Items { get; set; } = new(); }
            public class Secret { public int Id { get; set; } }

            public class InventoryContext : DbContext
            {
                public DbSet<Item> Items => Set<Item>();
                public DbSet<Warehouse> Warehouses => Set<Warehouse>();
                internal DbSet<Secret> Secrets => Set<Secret>();
            }
        }

        """;

    /// <summary>
    /// The API class that declares the context of <see cref="InventoryData"/>.
    /// </summary>
    internal const string InventoryApi = "namespace Contoso.Api { [ApiContext<Contoso.Data.InventoryContext>] public static class InventoryApi { } }";

    /// <summary>
    /// An entity type for the declarations of the API-class tests.
    /// </summary>
    internal const string ThingSource = "namespace Shop { public class Thing { public int Id { get; set; } } }";

    /// <summary>
    /// A marked context that a fault of another declaration in the same compilation must leave alone.
    /// </summary>
    internal const string ThirdContext = "namespace Other.Data { public class Third { public int Id { get; set; } } [ApiContext] public class ThirdContext : DbContext { public DbSet<Third> Thirds => Set<Third>(); } }";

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
    private static readonly string GraphQLAssembly = typeof(GraphQLApiServiceCollectionExtensions).Assembly.Location;

    private static readonly ImmutableArray<MetadataReference> References =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(path => !string.Equals(Path.GetFileName(path), Path.GetFileName(ODataAssembly), StringComparison.OrdinalIgnoreCase)
                && !string.Equals(Path.GetFileName(path), Path.GetFileName(GraphQLAssembly), StringComparison.OrdinalIgnoreCase))
            .Select(path => MetadataReference.CreateFromFile(path)),
    ];

    internal static CSharpCompilation Compile(params string[] sources)
        => Compile(sources.Select(s => CSharpSyntaxTree.ParseText(Usings + s, cancellationToken: TestContext.Current.CancellationToken)));

    /// <summary>
    /// Compiles each source under its file path, so that a test can name a file the compiler takes for generated
    /// code, such as <c>*.g.cs</c>. A source that starts with a comment, such as <c>// &lt;auto-generated/&gt;</c>, keeps
    /// that line first and gets the usings after it, so that the compiler still sees the header.
    /// </summary>
    internal static CSharpCompilation Compile(params (string Path, string Text)[] sources)
        => Compile(sources.Select(s => CSharpSyntaxTree.ParseText(WithUsings(s.Text), path: s.Path, cancellationToken: TestContext.Current.CancellationToken)));

    internal static GeneratorRun Run(params string[] sources)
        => Run(null, sources);

    /// <summary>
    /// Runs the generator over a compilation that references other assemblies, such as the libraries
    /// <see cref="BuildLibrary"/> builds.
    /// </summary>
    internal static GeneratorRun RunWithReferences(IEnumerable<MetadataReference> references, params string[] sources)
        => Run([new ApiGenerator()], null, Compile(sources).AddReferences(references));

    /// <summary>
    /// Builds a library assembly of another project: its sources compiled, with the generator's output when asked,
    /// under the given assembly name. The library must compile without warnings.
    /// </summary>
    internal static Library BuildLibrary(string name, bool generate, IEnumerable<MetadataReference> references, params string[] sources)
    {
        Compilation compilation = Compile(sources).WithAssemblyName(name).AddReferences(references);
        if (generate)
        {
            CSharpGeneratorDriver.Create(new ApiGenerator().AsSourceGenerator())
                .RunGeneratorsAndUpdateCompilation(compilation, out compilation, out _, TestContext.Current.CancellationToken);
        }

        using var stream = new MemoryStream();
        var emitted = compilation.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        emitted.Success.Should().BeTrue(string.Join("\n", emitted.Diagnostics));
        emitted.Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning).Should().BeEmpty();
        var image = stream.ToArray();
        return new Library(MetadataReference.CreateFromImage(image), image);
    }

    /// <summary>
    /// Runs the generator, with or without the OData package referenced; with it, the generator also emits
    /// the OData registration.
    /// </summary>
    internal static GeneratorRun RunOData(bool withPackage, params string[] sources)
        => RunOData(withPackage, null, sources);

    /// <summary>
    /// Runs the generator with the OData package referenced and documentation comments of the generated files
    /// diagnosed.
    /// </summary>
    internal static GeneratorRun RunODataDiagnosingDocumentation(params string[] sources)
        => RunOData(true, new CSharpParseOptions(documentationMode: DocumentationMode.Diagnose), sources);

    /// <summary>
    /// Runs the generator, with or without the GraphQL package referenced; with it, the generator also emits
    /// the GraphQL registration. Documentation comments of the generated files are diagnosed if asked.
    /// </summary>
    internal static GeneratorRun RunGraphQL(bool withPackage, bool diagnoseDocumentation, params string[] sources)
    {
        var compilation = Compile(sources);
        if (withPackage)
        {
            compilation = compilation.AddReferences(MetadataReference.CreateFromFile(GraphQLAssembly));
        }

        var parseOptions = diagnoseDocumentation ? new CSharpParseOptions(documentationMode: DocumentationMode.Diagnose) : null;
        return Run([new ApiGenerator()], parseOptions, compilation);
    }

    /// <summary>
    /// Runs the generator with both adapter packages referenced, so that it emits both registrations.
    /// </summary>
    internal static GeneratorRun RunWithBothAdapters(params string[] sources)
        => Run(
            [new ApiGenerator()],
            null,
            Compile(sources).AddReferences(MetadataReference.CreateFromFile(ODataAssembly), MetadataReference.CreateFromFile(GraphQLAssembly)));

    /// <summary>
    /// Runs the generator with both adapter packages referenced, and other assemblies, such as the libraries
    /// <see cref="BuildLibrary"/> builds.
    /// </summary>
    internal static GeneratorRun RunWithBothAdaptersAndReferences(IEnumerable<MetadataReference> references, params string[] sources)
        => Run(
            [new ApiGenerator()],
            null,
            Compile(sources).AddReferences(MetadataReference.CreateFromFile(ODataAssembly), MetadataReference.CreateFromFile(GraphQLAssembly)).AddReferences(references));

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
    /// Runs the analyzers over a compilation that references other assemblies, such as the libraries
    /// <see cref="BuildLibrary"/> builds, and returns their diagnostics as "ID:reported text".
    /// </summary>
    internal static async Task<string[]> AnalyzeWithReferences(IEnumerable<MetadataReference> references, params string[] sources)
        =>
        [
            .. (await AnalyzeDiagnostics(Compile(sources).AddReferences(references)))
                .Select(d => $"{d.Id}:{d.Location.SourceTree!.GetText().ToString(d.Location.SourceSpan)}"),
        ];

    /// <summary>
    /// Runs the analyzers over a compilation that references other assemblies and returns their diagnostics ordered by
    /// ID and position, so that a test can read their messages.
    /// </summary>
    internal static Task<Diagnostic[]> AnalyzeDiagnosticsWithReferences(IEnumerable<MetadataReference> references, params string[] sources)
        => AnalyzeDiagnostics(Compile(sources).AddReferences(references));

    /// <summary>
    /// Runs the analyzers over sources compiled under their file paths and returns their diagnostics as
    /// "ID:reported text".
    /// </summary>
    internal static async Task<string[]> Analyze(params (string Path, string Text)[] sources)
        =>
        [
            .. (await AnalyzeDiagnostics(sources))
                .Select(d => $"{d.Id}:{d.Location.SourceTree!.GetText().ToString(d.Location.SourceSpan)}"),
        ];

    /// <summary>
    /// Runs the analyzers and returns their diagnostics ordered by ID and position.
    /// </summary>
    internal static Task<Diagnostic[]> AnalyzeDiagnostics(params string[] sources)
        => AnalyzeDiagnostics(Compile(sources));

    /// <summary>
    /// Runs the analyzers over sources compiled under their file paths and returns their diagnostics ordered by ID and
    /// position.
    /// </summary>
    internal static Task<Diagnostic[]> AnalyzeDiagnostics(params (string Path, string Text)[] sources)
        => AnalyzeDiagnostics(Compile(sources));

    /// <summary>
    /// Runs the generator over a compilation that references other assemblies, then the analyzers over its output, and
    /// returns the analyzer diagnostics ordered by ID and message. Unlike <see cref="AnalyzeWithReferences"/> it does
    /// not require the generator to report no errors, and it reads no source of a diagnostic, so that one at
    /// <see cref="Location.None"/> can be asserted.
    /// </summary>
    internal static async Task<Diagnostic[]> AnalyzeWithGeneratorDiagnostics(IEnumerable<MetadataReference> references, params string[] sources)
        => (await AnalyzeWithGenerators([], Compile(sources).AddReferences(references))).Diagnostics;

    /// <summary>
    /// Does what <see cref="AnalyzeWithGeneratorDiagnostics(IEnumerable{MetadataReference}, string[])"/> does, over
    /// sources compiled under their file paths.
    /// </summary>
    internal static async Task<Diagnostic[]> AnalyzeWithGeneratorDiagnostics(IEnumerable<MetadataReference> references, params (string Path, string Text)[] sources)
        => (await AnalyzeWithGenerators([], Compile(sources).AddReferences(references))).Diagnostics;

    /// <summary>
    /// Does what <see cref="AnalyzeWithGeneratorDiagnostics(IEnumerable{MetadataReference}, string[])"/> does, with other
    /// generators running beside the generator, and also returns the output compilation, so that a test can read what
    /// each generator added. A test that needs the generator's own file picks the tree whose path ends in
    /// <c>Api.g.cs</c>.
    /// </summary>
    internal static Task<(Diagnostic[] Diagnostics, Compilation Output)> AnalyzeWithGeneratorDiagnostics(
        IEnumerable<MetadataReference> references,
        IIncrementalGenerator[] extra,
        params (string Path, string Text)[] sources)
        => AnalyzeWithGenerators(extra, Compile(sources).AddReferences(references));

    /// <summary>
    /// Runs the driver of an earlier run again after replacing the source of one of its trees, and returns the
    /// generated text and the reasons of the tracked output steps.
    /// </summary>
    internal static (string[] Generated, IncrementalStepRunReason[] Reasons) Rerun(GeneratorRun first, int tree, Func<string, string> edit)
    {
        var result = RunEdited(first, tree, edit);
        return (
            [.. result.GeneratedTrees.Select(t => t.GetText(TestContext.Current.CancellationToken).ToString())],
            [.. result.Results.Single().TrackedOutputSteps.SelectMany(step => step.Value).SelectMany(step => step.Outputs).Select(output => output.Reason)]);
    }

    /// <summary>
    /// Adds a property to the <c>Product</c> entity of the <c>Shop</c> model in the first tree and asserts that the
    /// step that reduces the context to the names the adapter outputs need stays cached or unchanged, while an output
    /// is modified, because the entity table describes the new property.
    /// </summary>
    internal static void AssertEntityPropertyEditLeavesAdapterOutputCached(GeneratorRun first)
    {
        var result = RunEdited(first, 0, text => text.Replace("public double Price { get; set; }", "public double Price { get; set; } public string Colour { get; set; } = \"\";", StringComparison.Ordinal));
        var tracked = result.Results.Single();
        tracked.TrackedSteps[ApiGenerator.AdapterContextModelStep].SelectMany(step => step.Outputs).Select(output => output.Reason)
            .Should().NotBeEmpty().And.OnlyContain(
                reason => reason == IncrementalStepRunReason.Cached || reason == IncrementalStepRunReason.Unchanged,
                "the adapter registrations name only the context, which a property edit leaves as it was");
        tracked.TrackedOutputSteps.SelectMany(step => step.Value).SelectMany(step => step.Outputs).Select(output => output.Reason)
            .Should().Contain(IncrementalStepRunReason.Modified, "the entity table describes the new property");
    }

    /// <summary>
    /// Returns the statement that registers the hooks of the entity type of one set in the hook table, so that a test
    /// can assert what is inside it. The statement must exist: a test of an entity that deliberately has no hooks uses
    /// <see cref="EntityBlockOrEmpty"/>. The entity type is read from the set's entry, because the hook statement names
    /// the type, not the set.
    /// </summary>
    internal static string EntityBlock(string generated, string setName)
    {
        var block = EntityBlockOrEmpty(generated, setName);
        block.Should().NotBeEmpty($"the hook table of the generated code has a statement for set '{setName}':\n{generated}");
        return block;
    }

    /// <summary>
    /// Returns the statement that registers the hooks of the entity type of one set in the hook table, or an empty
    /// string when the entity has no hooks and so no statement, for a test that asserts what the entity does not get.
    /// </summary>
    internal static string EntityBlockOrEmpty(string generated, string setName)
    {
        var entry = TableEntityBlock(generated, setName);
        var type = entry[entry.IndexOf('<', StringComparison.Ordinal)..(entry.IndexOf(">(\n", StringComparison.Ordinal) + 1)];
        var start = generated.IndexOf("builder.Entity" + type + "(static entity =>", StringComparison.Ordinal);
        if (start < 0)
        {
            return string.Empty;
        }

        var end = generated.IndexOf(");\n", start, StringComparison.Ordinal);
        return generated[start..end];
    }

    /// <summary>
    /// Returns the entry of one entity set in the generated <c>Sets()</c> list, which both the entity table and the hook
    /// table read, so that a test can assert what is inside it.
    /// </summary>
    internal static string TableEntityBlock(string generated, string setName)
    {
        var table = generated.IndexOf(" Sets() =>", StringComparison.Ordinal);
        (table >= 0).Should().BeTrue($"No entity sets in:\n{generated}");
        var marker = $">(\n                    \"{setName}\",\n";
        var start = generated.IndexOf(marker, table, StringComparison.Ordinal);
        (start >= 0).Should().BeTrue($"No entity set '{setName}' in the table of:\n{generated}");
        start = generated.LastIndexOf("new global::LittleMonkeyGene.EntitySetEntry<", start, StringComparison.Ordinal);
        var end = generated.IndexOf("]),\n", start, StringComparison.Ordinal);
        return generated[start..end];
    }

    /// <summary>
    /// Compiles the output of a run and loads it into a collectible load context of its own, so that a test can run
    /// the generated code. The library's own assemblies resolve to those the test already loaded; libraries built by
    /// <see cref="BuildLibrary"/> are loaded into the same context.
    /// </summary>
    internal static System.Reflection.Assembly Load(GeneratorRun run, params Library[] libraries)
    {
        using var stream = new MemoryStream();
        var emitted = run.Output.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        emitted.Success.Should().BeTrue(string.Join("\n", emitted.Diagnostics));
        stream.Position = 0;
        var context = new System.Runtime.Loader.AssemblyLoadContext("Generated", isCollectible: true);

        // The libraries go into the same load context first, so that the output's references to them resolve there.
        foreach (var library in libraries)
        {
            using var image = new MemoryStream(library.Image);
            context.LoadFromStream(image);
        }

        return context.LoadFromStream(stream);
    }

    private static CSharpCompilation Compile(IEnumerable<SyntaxTree> trees)
        => CSharpCompilation.Create(
            "Sample",
            trees,
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

    // The usings go after a leading comment line, so that a header such as "// <auto-generated/>" stays first, where
    // the compiler looks for it.
    private static string WithUsings(string text)
    {
        if (!text.StartsWith("//", StringComparison.Ordinal))
        {
            return Usings + text;
        }

        if (!text.Contains('\n', StringComparison.Ordinal))
        {
            text += "\n";
        }

        var end = text.IndexOf('\n', StringComparison.Ordinal) + 1;
        return text[..end] + Usings + text[end..];
    }

    private static async Task<(Diagnostic[] Diagnostics, Compilation Output)> AnalyzeWithGenerators(IIncrementalGenerator[] extra, Compilation input)
    {
        CSharpGeneratorDriver.Create([new ApiGenerator().AsSourceGenerator(), .. extra.Select(static g => g.AsSourceGenerator())])
            .RunGeneratorsAndUpdateCompilation(input, out var generated, out _, TestContext.Current.CancellationToken);
        var diagnostics = await generated.WithAnalyzers(AllAnalyzers()).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
        return (
            [
                .. diagnostics
                    .OrderBy(d => d.Id, StringComparer.Ordinal)
                    .ThenBy(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparer.Ordinal),
            ],
            generated);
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

    private static async Task<Diagnostic[]> AnalyzeDiagnostics(CSharpCompilation input)
    {
        CSharpGeneratorDriver.Create([new ApiGenerator().AsSourceGenerator()])
            .RunGeneratorsAndUpdateCompilation(input, out var generated, out var generatorDiagnostics, TestContext.Current.CancellationToken);

        // Every analyzer test must run against code that compiles, or a silent result proves nothing.
        var errors = generatorDiagnostics.Concat(generated.GetDiagnostics(TestContext.Current.CancellationToken))
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.ToString())
            .ToArray();
        errors.Should().BeEmpty("the analyzed source must compile");
        var compilation = generated.WithAnalyzers(AllAnalyzers());
        var diagnostics = await compilation.GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
        return
        [
            .. diagnostics
                .OrderBy(d => d.Id, StringComparer.Ordinal)
                .ThenBy(d => d.Location.SourceSpan.Start),
        ];
    }

    private static ImmutableArray<DiagnosticAnalyzer> AllAnalyzers()
        => [new Analyzers.HookClassAnalyzer(), new Analyzers.CallerContextAnalyzer(), new Analyzers.CallerChainAnalyzer(), new Analyzers.ScopeAnalyzer(), new Analyzers.RestierNameAnalyzer(), new Analyzers.OperationAnalyzer(), new Analyzers.ConfigureApiAnalyzer(), new Analyzers.ProjectWithoutContextAnalyzer(), new Analyzers.ContextDeclarationAnalyzer()];

    private static GeneratorDriverRunResult RunEdited(GeneratorRun first, int tree, Func<string, string> edit)
    {
        var old = first.InputTrees[tree];
        var text = edit(old.GetText(TestContext.Current.CancellationToken).ToString());
        text.Should().NotBe(old.GetText(TestContext.Current.CancellationToken).ToString(), "the edit must change the tree");
        var edited = first.Inputs
            .ReplaceSyntaxTree(old, CSharpSyntaxTree.ParseText(text, (CSharpParseOptions)old.Options, cancellationToken: TestContext.Current.CancellationToken));
        return first.Driver.RunGenerators(edited, TestContext.Current.CancellationToken).GetRunResult();
    }
}
