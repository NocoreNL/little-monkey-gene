using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LittleMonkeyGene.Generators;

/// <summary>
/// Emits, for every database context declared with <c>[ApiContext]</c> on the context or <c>[ApiContext&lt;TContext&gt;]</c>
/// on an API class, the code that registers the project's hook
/// classes and those its referenced assemblies list in their <c>LittleMonkeyGeneHooks</c> attribute, fills the hook
/// table and registers the neutral entity table the adapters build their descriptors from; and, for each adapter the
/// compilation references, the adapter's registration method. In a project without a marked context it emits the
/// <c>LittleMonkeyGeneHooks</c> assembly attribute that lists the project's public hook and caller context classes for
/// the context's project. The emitted code names every type directly, so nothing is discovered at run time.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class ApiGenerator : IIncrementalGenerator
{
    /// <summary>
    /// The tracking name of the step that reduces each context to the names the adapter outputs need, so that a test
    /// can tell whether an edit re-ran them.
    /// </summary>
    internal const string AdapterContextModelStep = "AdapterContextModel";

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        // A context is declared by [ApiContext] on itself or by [ApiContext<TContext>] on an API class; the two forms
        // need two providers, as neither metadata name matches the other. Records are read in the API-class form so
        // that they reach the drop rule; they never yield a model. An argument that does not resolve declares nothing.
        var onContext = context.SyntaxProvider.ForAttributeWithMetadataName(
            KnownNames.ApiContextAttribute,
            static (node, _) => node is ClassDeclarationSyntax,
            static (attributed, _) => Declare((INamedTypeSymbol)attributed.TargetSymbol, (INamedTypeSymbol)attributed.TargetSymbol, attributed.SemanticModel.Compilation));
        var onApiClass = context.SyntaxProvider.ForAttributeWithMetadataName(
            KnownNames.ApiContextAttributeOfT,
            static (node, _) => node is ClassDeclarationSyntax or RecordDeclarationSyntax,
            static (attributed, _) => attributed.Attributes[0].AttributeClass?.TypeArguments[0] is INamedTypeSymbol { TypeKind: not TypeKind.Error } declared
                ? Declare(declared, (INamedTypeSymbol)attributed.TargetSymbol, attributed.SemanticModel.Compilation)
                : null);

        // The drop rule across declarations: a context declared twice, or a declaration whose generated names another
        // declaration or a type of the compilation takes, gets no code. ContextDeclarations.Generated applies the same rule for the analyzers.
        var contexts = onContext.Collect().Combine(onApiClass.Collect()).SelectMany(static (all, _) =>
            ContextDeclarations.Kept(
                [.. all.Left, .. all.Right.OfType<Declared>()],
                static d => d.ContextKey,
                static d => d.GeneratedNames,
                static d => d.NameTaken,
                static d => d.Model is not null)
            .Select(static d => d.Model!)
            .ToImmutableArray());

        // Hooks, caller context classes and operations are found by the interfaces they implement, so every class or
        // record with a base list is inspected once, for all three.
        var classes = context.SyntaxProvider.CreateSyntaxProvider(
            static (node, _) => node is ClassDeclarationSyntax { BaseList: not null } or RecordDeclarationSyntax { BaseList: not null },
            static (syntax, cancellationToken) =>
                syntax.SemanticModel.GetDeclaredSymbol(syntax.Node, cancellationToken) is INamedTypeSymbol type
                    ? ReadClass(type, syntax.SemanticModel.Compilation)
                    : null)
            .Where(static models => models is { Hook: not null } or { CallerContext: not null } or { Operation: not null })
            .Select(static (models, _) => models!)
            .Collect();

        var hooks = classes.Select(static (all, _) => new EquatableArray<HookModel>(
            all.Select(static m => m.Hook).OfType<HookModel>().Distinct().OrderBy(static h => h.Type, StringComparer.Ordinal).ToImmutableArray()));
        var callerContexts = classes.Select(static (all, _) => new EquatableArray<CallerContextModel>(
            all.Select(static m => m.CallerContext).OfType<CallerContextModel>().Distinct().OrderBy(static c => c.Type, StringComparer.Ordinal).ToImmutableArray()));
        var operations = classes.Select(static (all, _) => new EquatableArray<OperationModel>(
            all.Select(static m => m.Operation).OfType<OperationModel>().Distinct().OrderBy(static o => o.Type, StringComparer.Ordinal).ToImmutableArray()));

        // An operation goes to the context whose entities it names, so every context's entity types are needed.
        var allEntities = contexts
            .Select(static (marked, _) => marked.Entities)
            .Collect()
            .Select(static (all, _) => new EquatableArray<string>(
                all.SelectMany(static entities => entities.Select(static e => e.Type)).Distinct().OrderBy(static t => t, StringComparer.Ordinal).ToImmutableArray()));

        // The classes that referenced assemblies list in their LittleMonkeyGeneHooks attribute, once per type. The
        // compilation changes with every edit, but the transform projects it to equatable models, so that the steps
        // after it stay cached. Local classes come first, then referenced ones, each list ordered by name; a class that
        // is both, as through a linked file, is registered once, as the local class that C# names.
        // Only a project with wired contexts registers referenced classes, so a hook library or a test project reads
        // nothing. HookClassAnalyzer reports what is wrong with them (LMG035, LMG009, LMG036), against the same
        // listings and entities.
        var hasContexts = contexts.Collect().Select(static (all, _) => !all.IsEmpty);
        var referenced = context.CompilationProvider.Combine(hasContexts).Select(static (input, cancellationToken) =>
            input.Right ? ReadReferenced(input.Left, cancellationToken) : default);
        var allHooks = hooks.Combine(referenced).Select(static (input, _) => new EquatableArray<HookModel>(
            WithReferenced(input.Left, input.Right.Select(static r => r.Hook).OfType<HookModel>(), static h => h.Type)));

        // The referenced hooks that are not local, for the startup log of those that match no entity or are limited to
        // other contexts.
        var referencedHooks = hooks.Combine(referenced).Select(static (input, _) =>
        {
            var local = new HashSet<string>(input.Left.Select(static h => h.Type), StringComparer.Ordinal);
            return new EquatableArray<ReferencedClass>([.. input.Right.Where(r => r.Hook is not null && !local.Contains(r.Type))]);
        });
        var allCallerContexts = callerContexts.Combine(referenced).Select(static (input, _) => new EquatableArray<CallerContextModel>(
            WithReferenced(input.Left, input.Right.Select(static r => r.CallerContext).OfType<CallerContextModel>(), static c => c.Type)));

        // The referenced caller context classes that are not local, for the startup log of those limited to other contexts.
        var referencedCallerContexts = callerContexts.Combine(referenced).Select(static (input, _) =>
        {
            var local = new HashSet<string>(input.Left.Select(static c => c.Type), StringComparer.Ordinal);
            return new EquatableArray<ReferencedClass>([.. input.Right.Where(r => r.CallerContext is not null && !local.Contains(r.Type))]);
        });

        context.RegisterSourceOutput(
            contexts.Combine(allHooks).Combine(allCallerContexts).Combine(operations).Combine(allEntities).Combine(referencedHooks).Combine(referencedCallerContexts),
            static (output, input) =>
            {
                var ((((((marked, hookModels), callerContextModels), operationModels), entityTypes), referencedHookModels), referencedCallerContextModels) = input;
                output.AddSource(
                    $"{(marked.Namespace is null ? string.Empty : marked.Namespace + ".")}{SourceText.ApiClassName(marked.Name)}.g.cs",
                    Emitter.Emit(
                        marked,
                        hookModels,
                        callerContextModels,
                        OperationEmitter.Of(operationModels, marked, entityTypes),
                        referencedHookModels,
                        referencedCallerContextModels));
            });

        // A project that declares no context lists its hook and caller context classes in an assembly attribute, which
        // the generator of the context's project reads. Only the listed names feed the output, so that an edit to a hook
        // body leaves it cached. A declaration counts even when it gets no wiring, as ContextDeclarations.IsDeclaration
        // says: [ApiContext] on a class, not a record, and [ApiContext<TContext>] on a class or a record.
        var markedContexts = context.SyntaxProvider.ForAttributeWithMetadataName(
            KnownNames.ApiContextAttribute,
            static (node, _) => node is ClassDeclarationSyntax,
            static (attributed, _) => !((INamedTypeSymbol)attributed.TargetSymbol).IsOpenGeneric())
            .Where(static marked => marked)
            .Collect();
        var apiClasses = context.SyntaxProvider.ForAttributeWithMetadataName(
            KnownNames.ApiContextAttributeOfT,
            static (node, _) => node is ClassDeclarationSyntax or RecordDeclarationSyntax,
            static (attributed, _) => !((INamedTypeSymbol)attributed.TargetSymbol).IsOpenGeneric())
            .Where(static marked => marked)
            .Collect();
        var hasMarkedContext = markedContexts.Combine(apiClasses).Select(static (all, _) => !all.Left.IsEmpty || !all.Right.IsEmpty);
        var listed = classes.Select(static (all, _) => new EquatableArray<string>(
            all.Select(static m => m.Listed).OfType<string>().Distinct().OrderBy(static t => t, StringComparer.Ordinal).ToImmutableArray()));
        context.RegisterSourceOutput(
            listed.Combine(hasMarkedContext),
            static (output, input) =>
            {
                if (!input.Right && input.Left.Count > 0)
                {
                    output.AddSource(HooksAttributeEmitter.HintName, HooksAttributeEmitter.Emit(input.Left));
                }
            });

        // The adapters' registration methods name only the context, so they depend on its names and the adapters present
        // only: an edit to a hook or an entity leaves them cached.
        var adapters = context.CompilationProvider
            .Select(static (compilation, _) => new AdapterPresence(
                compilation.GetTypeByMetadataName(KnownNames.ODataAdapterMarker) is not null,
                compilation.GetTypeByMetadataName(KnownNames.GraphQLAdapterMarker) is not null));
        context.RegisterSourceOutput(
            contexts.Select(static (marked, _) => AdapterContextModel.Of(marked)).WithTrackingName(AdapterContextModelStep).Combine(adapters),
            static (output, input) =>
            {
                if (input.Right.OData)
                {
                    output.AddSource(AdapterEmitter.ODataHintName(input.Left), AdapterEmitter.EmitOData(input.Left));
                }

                if (input.Right.GraphQL)
                {
                    output.AddSource(AdapterEmitter.GraphQLHintName(input.Left), AdapterEmitter.EmitGraphQL(input.Left));
                }
            });
    }

    /// <summary>
    /// Reads, once per type, the classes the referenced assemblies list in their <c>LittleMonkeyGeneHooks</c> attribute,
    /// as the models the generator wires, ordered by name. A type listed by two assemblies is wired for the
    /// alphabetically first. A stale listing is left out; <c>HookClassAnalyzer</c> reports it (LMG035).
    /// </summary>
    private static EquatableArray<ReferencedClass> ReadReferenced(Compilation compilation, CancellationToken cancellationToken)
        => new(ReferencedClasses.For(compilation, cancellationToken).Merged
            .Where(static listed => listed.IsRegistrable)
            .Select(static listed => new ReferencedClass(listed.Name, listed.Assembly, listed.ReadHook(), listed.ReadCallerContext()))
            .ToImmutableArray());

    /// <summary>
    /// Appends to the local models the referenced ones whose class is not local, so that a class that is both, as
    /// through a linked file, is registered once, as the local class that C# names.
    /// </summary>
    private static ImmutableArray<T> WithReferenced<T>(IEnumerable<T> local, IEnumerable<T> referenced, Func<T, string> type)
    {
        var localModels = local.ToList();
        var localTypes = new HashSet<string>(localModels.Select(type), StringComparer.Ordinal);
        return [.. localModels.Concat(referenced.Where(m => !localTypes.Contains(type(m))))];
    }

    /// <summary>
    /// Reduces one declaration to what the merge compares, with the model of the context when the declaration has no
    /// fault.
    /// </summary>
    private static Declared Declare(INamedTypeSymbol declared, INamedTypeSymbol declaration, Compilation compilation)
        => new(
            ContextDeclarations.ContextKey(declared),
            new EquatableArray<string>(ContextDeclarations.GeneratedNames(declaration, declared)),
            ContextDeclarations.IsNameTaken(declaration, declared, compilation),
            ContextReader.Read(declared, declaration, compilation));

    private static ClassModels ReadClass(INamedTypeSymbol type, Compilation compilation)
        => new(
            ModelReader.ReadHook(type),
            ModelReader.ReadCallerContext(type),
            OperationReader.Read(type, compilation),
            type.IsListableFromOtherProject() ? type.FullName() : null);
}
