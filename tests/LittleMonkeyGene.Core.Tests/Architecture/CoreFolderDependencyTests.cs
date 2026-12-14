namespace LittleMonkeyGene.Core.Tests.Architecture;

/// <summary>
/// The folders of LittleMonkeyGene.Core depend on each other in one direction only: a folder references the folders in the
/// layers below it, never a folder in its own layer or above it. Everything in Core is in the namespace
/// <c>LittleMonkeyGene</c>, so nothing but this test keeps the folders apart.
/// </summary>
public sealed class CoreFolderDependencyTests
{
    /// <summary>
    /// The layers of Core, lowest first; a folder may only reference folders in an earlier layer.
    /// </summary>
    private static readonly string[][] Layers =
    [
        [CoreFolderGraph.Root, "Configuration", "Descriptors", "Diagnostics", "Results"],
        ["Expressions"],
        ["Contexts"],
        ["Scopes"],
        ["Hooks"],
        ["Writes"],
        ["Model"],
        ["Guards"],
        ["Exposure", "Projection"],
        ["Pipeline"],
        ["Operations"],
        ["Validation"],
        ["InProcess"],
        ["Sets"],
    ];

    /// <summary>
    /// The references against the layers that Core still has; allowed for now, see #37 and #39. Remove an edge when
    /// the refactor that ends it lands; never add one.
    /// </summary>
    private static readonly HashSet<FolderEdge> KnownUpwardEdges =
    [
        new("Contexts", "Pipeline"), // OperationScope.Unit is the pipeline's UnitOfWork.
        new("Model", "Exposure"), // ApiModel holds HiddenValues.
        new("Model", "Guards"), // NavigationBinding guards its navigation with GuardSession.
        new("Model", "InProcess"), // ApiModelBuilder registers caller contexts; EntityBinding<T> uses RefusedCallFinder.
        new("Model", "Operations"), // ApiModelBuilder builds the operation bindings.
        new("Model", "Pipeline"), // EntityBinding<T> builds the writes and runs them (#37).
        new("Model", "Projection"), // NavigationBinding shapes collections with CollectionShape and OrderingTerm.
        new("Model", "Validation"), // ApiModel runs ApiModelValidator.
        new("Operations", "InProcess"), // Actions and functions call back through IApiCaller, ApiQuery and ApiResult.
        new("Scopes", "Hooks"), // ScopeDefinition calls IScoped<T>.
        new("Writes", "Guards"), // ConcurrencyTokens reads keys through EntityModelIndex.
    ];

    private static readonly IReadOnlyDictionary<FolderEdge, IReadOnlySet<string>> Edges = CoreFolderGraph.Read();

    [Fact]
    public void Every_folder_of_Core_is_in_a_layer()
    {
        var folders = Edges.Keys.SelectMany(e => new[] { e.From, e.To }).Distinct();

        folders.Should().BeSubsetOf(Layers.SelectMany(l => l), "a new folder of Core is given a layer here");
    }

    [Fact]
    public void A_folder_references_only_the_layers_below_it()
    {
        var upward = Edges
            .Where(e => !KnownUpwardEdges.Contains(e.Key) && Layer(e.Key.To) >= Layer(e.Key.From))
            .Select(e => $"{e.Key}: {string.Join(", ", e.Value)}");

        upward.Should().BeEmpty("a type belongs in a folder below the folders that use it");
    }

    [Fact]
    public void Every_known_upward_edge_still_exists()
    {
        KnownUpwardEdges.Where(e => !Edges.ContainsKey(e)).Select(e => e.ToString()).Should().BeEmpty("an edge that is gone is removed from the known edges, so that it cannot come back");
    }

    [Fact]
    public void Every_known_edge_goes_against_the_layers()
    {
        KnownUpwardEdges.Where(e => Layer(e.To) < Layer(e.From)).Select(e => e.ToString()).Should().BeEmpty("an edge the layers allow is not listed as known");
    }

    private static int Layer(string folder) => Array.FindIndex(Layers, l => l.Contains(folder));
}
