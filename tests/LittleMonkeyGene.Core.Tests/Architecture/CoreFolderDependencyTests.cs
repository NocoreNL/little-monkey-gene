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
    /// The references against the layers that Core still has, each with the exact type references that cause it;
    /// allowed for now, see #37 and #39. Remove a cause or an edge when the refactor that ends it lands; never add one.
    /// </summary>
    private static readonly Dictionary<FolderEdge, string[]> KnownUpwardEdges = new()
    {
        // OperationScope.Unit is the pipeline's UnitOfWork.
        [new("Contexts", "Pipeline")] = ["OperationScope -> UnitOfWork"],

        // ApiModel holds HiddenValues.
        [new("Model", "Exposure")] = ["ApiModel -> HiddenValues"],

        // The bindings guard their navigations with GuardSession.
        [new("Model", "Guards")] =
        [
            "EntityBinding -> GuardSession",
            "EntityBinding`1 -> GuardSession",
            "NavigationBinding -> GuardSession",
            "NavigationBinding`2 -> GuardSession",
        ],

        // ApiModelBuilder registers caller contexts; EntityBinding<T> uses RefusedCallFinder.
        [new("Model", "InProcess")] =
        [
            "ApiModel -> CallerContextRegistration",
            "ApiModelBuilder -> CallerContextRegistration",
            "ApiModelBuilder -> ICallerContext`1",
            "EntityBinding`1 -> RefusedCallFinder",
        ],

        // ApiModelBuilder builds the operation bindings.
        [new("Model", "Operations")] =
        [
            "ApiModel -> OperationBinding",
            "ApiModelBuilder -> ActionContext",
            "ApiModelBuilder -> ActionOutcome",
            "ApiModelBuilder -> BindingKind",
            "ApiModelBuilder -> EntityCarriage",
            "ApiModelBuilder -> FunctionContext",
            "ApiModelBuilder -> IAction`2",
            "ApiModelBuilder -> IAsyncBoundFunction`3",
            "ApiModelBuilder -> IAsyncCollectionFunction`3",
            "ApiModelBuilder -> IAsyncFunction`2",
            "ApiModelBuilder -> IBoundAction`3",
            "ApiModelBuilder -> IBoundFunction`3",
            "ApiModelBuilder -> ICollectionAction`3",
            "ApiModelBuilder -> ICollectionFunction`3",
            "ApiModelBuilder -> IFunction`2",
            "ApiModelBuilder -> OperationBinding",
            "ApiModelBuilder -> OperationBinding`1",
            "ApiModelBuilder -> OperationBuilder`1",
            "ApiModelBuilder -> OperationKind",
        ],

        // EntityBinding<T> builds the writes and runs them (#37).
        [new("Model", "Pipeline")] =
        [
            "EntityBinding -> WriteResult",
            "EntityBinding`1 -> DeleteOperation`1",
            "EntityBinding`1 -> EntityReread`1",
            "EntityBinding`1 -> InsertOperation`1",
            "EntityBinding`1 -> ReplaceOperation`1",
            "EntityBinding`1 -> UpdateOperation`1",
            "EntityBinding`1 -> WriteResult",
            "EntityBinding`1 -> WriteRunner",
        ],

        // The bindings select with EntitySelection; NavigationBinding shapes collections with CollectionShape and
        // OrderingTerm.
        [new("Model", "Projection")] =
        [
            "EntityBinding -> EntitySelection",
            "EntityBinding`1 -> EntitySelection",
            "NavigationBinding -> CollectionShape",
            "NavigationBinding`2 -> CollectionShape",
            "NavigationBinding`2 -> OrderingTerm",
        ],

        // ApiModel runs ApiModelValidator.
        [new("Model", "Validation")] = ["ApiModel -> ApiModelValidationException", "ApiModel -> ApiModelValidator"],

        // Actions and functions call back through IApiCaller, ApiQuery and ApiResult.
        [new("Operations", "InProcess")] =
        [
            "ActionRunner -> IApiCaller",
            "FunctionRunner -> ApiQuery`1",
            "FunctionRunner -> IApiCaller",
            "IFunctionApi -> ApiQuery`1",
            "UnitCaller -> ApiQuery`1",
            "UnitCaller -> IApiCaller",
            "UnitCaller -> QuerySource`1",
        ],

        // ScopeDefinition calls IScoped<T>.
        [new("Scopes", "Hooks")] = ["ScopeDefinition -> IScoped`1"],

        // ConcurrencyTokens reads keys through EntityModelIndex.
        [new("Writes", "Guards")] = ["ConcurrencyTokens -> EntityModelIndex"],
    };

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
            .Where(e => !KnownUpwardEdges.ContainsKey(e.Key) && Layer(e.Key.To) >= Layer(e.Key.From))
            .Select(e => $"{e.Key}: {string.Join(", ", e.Value)}");

        upward.Should().BeEmpty("a type belongs in a folder below the folders that use it");
    }

    [Fact]
    public void A_known_upward_edge_gains_no_cause()
    {
        var added = KnownUpwardEdges
            .Where(e => Edges.ContainsKey(e.Key))
            .SelectMany(e => Edges[e.Key].Except(e.Value).Select(c => $"{e.Key}: {c}"));

        added.Should().BeEmpty("a known edge against the layers is no licence to reference more along it; move the type instead");
    }

    [Fact]
    public void Every_known_upward_edge_still_exists()
    {
        KnownUpwardEdges.Keys.Where(e => !Edges.ContainsKey(e)).Select(e => e.ToString()).Should().BeEmpty("an edge that is gone must be removed from KnownUpwardEdges, so that it cannot come back");
    }

    [Fact]
    public void Every_known_cause_still_exists()
    {
        var gone = KnownUpwardEdges
            .Where(e => Edges.ContainsKey(e.Key))
            .SelectMany(e => e.Value.Except(Edges[e.Key]).Select(c => $"{e.Key}: {c}"));

        gone.Should().BeEmpty("a cause that is gone must be removed from its edge in KnownUpwardEdges, so that it cannot come back");
    }

    [Fact]
    public void Every_known_edge_goes_against_the_layers()
    {
        KnownUpwardEdges.Keys.Where(e => Layer(e.To) < Layer(e.From)).Select(e => e.ToString()).Should().BeEmpty("an edge the layers allow is not listed as known");
    }

    private static int Layer(string folder) => Array.FindIndex(Layers, l => l.Contains(folder));
}
