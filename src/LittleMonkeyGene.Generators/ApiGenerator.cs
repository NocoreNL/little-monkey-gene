using System.Collections.Immutable;
using LittleMonkeyGene.Generators.Tables;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LittleMonkeyGene.Generators;

/// <summary>
/// Emits, for every database context marked with <c>[ApiContext]</c>, the code that registers the project's hook
/// classes and those its referenced assemblies list in their <c>LittleMonkeyGeneHooks</c> attribute, fills the hook
/// table and registers the neutral entity table the adapters build their descriptors from; and, for each adapter the
/// compilation references, the adapter's registration method. In a project without a marked context it emits the
/// <c>LittleMonkeyGeneHooks</c> assembly attribute that lists the project's public hook and caller context classes for
/// the context's project. The emitted code names every type directly, so nothing is discovered at run time.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class ApiGenerator : IIncrementalGenerator
{
    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var contexts = context.SyntaxProvider.ForAttributeWithMetadataName(
            KnownNames.ApiContextAttribute,
            static (node, _) => node is ClassDeclarationSyntax,
            static (attributed, _) => ReadContext((INamedTypeSymbol)attributed.TargetSymbol, attributed.SemanticModel.Compilation))
            .Where(static marked => marked is not null)
            .Select(static (marked, _) => marked!.Value);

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
            .Select(static (marked, _) => marked.Context.Entities)
            .Collect()
            .Select(static (all, _) => new EquatableArray<string>(
                all.SelectMany(static entities => entities.Select(static e => e.Type)).Distinct().OrderBy(static t => t, StringComparer.Ordinal).ToImmutableArray()));

        // The classes that referenced assemblies list in their LittleMonkeyGeneHooks attribute. The compilation changes
        // with every edit, but the transform projects it to equatable models, so that the steps after it stay cached.
        // Local classes come first, then referenced ones, each list ordered by name; a class that is both, as through
        // a linked file, is registered once, as the local class that C# names.
        // Only a project with wired contexts registers referenced classes, so a hook library or a test project reads
        // nothing.
        var hasContexts = contexts.Collect().Select(static (all, _) => !all.IsEmpty);
        var referenced = context.CompilationProvider.Combine(hasContexts).Select(static (input, cancellationToken) =>
            input.Right ? ReadReferenced(input.Left, cancellationToken) : default);
        var allHooks = hooks.Combine(referenced).Select(static (input, _) => new EquatableArray<HookModel>(
            Merge(input.Left, input.Right.Select(static r => r.Hook).OfType<HookModel>(), static h => h.Type)));

        // The referenced hooks that survive the merge, for the startup log of those that match no entity.
        var referencedHooks = hooks.Combine(referenced).Select(static (input, _) =>
        {
            var local = new HashSet<string>(input.Left.Select(static h => h.Type), StringComparer.Ordinal);
            return new EquatableArray<ReferencedClass>(
                Merge([], input.Right.Where(r => r.Hook is not null && !local.Contains(r.Type)), static r => r.Type));
        });
        var allCallerContexts = callerContexts.Combine(referenced).Select(static (input, _) => new EquatableArray<CallerContextModel>(
            Merge(input.Left, input.Right.Select(static r => r.CallerContext).OfType<CallerContextModel>(), static c => c.Type)));

        context.RegisterSourceOutput(
            contexts.Combine(allHooks).Combine(allCallerContexts).Combine(operations).Combine(allEntities).Combine(referencedHooks),
            static (output, input) =>
            {
                var ((((((marked, table), hookModels), callerContextModels), operationModels), entityTypes), referencedHookModels) = input;
                output.AddSource(
                    $"{(marked.Namespace is null ? string.Empty : marked.Namespace + ".")}{SourceText.ApiClassName(marked.Name)}.g.cs",
                    Emitter.Emit(marked, table, hookModels, callerContextModels, OperationEmitter.Of(operationModels, marked, entityTypes), referencedHookModels));
            });

        // Referenced classes are read only where a context is wired, so only there is a stale listing reported.
        context.RegisterSourceOutput(
            referenced,
            static (output, referencedClasses) =>
            {
                foreach (var unavailable in referencedClasses.Where(static r => !r.IsAvailable))
                {
                    output.ReportDiagnostic(Diagnostic.Create(
                        Analyzers.DiagnosticDescriptors.ReferencedHookUnavailable, Location.None, unavailable.Type, unavailable.Assembly));
                }
            });

        // The base classes and interfaces of every marked context's entities, for LMG038 on referenced sources.
        var allEntityBaseTypes = contexts
            .Select(static (marked, _) => marked.Context.Entities)
            .Collect()
            .Select(static (all, _) => new EquatableArray<string>(
                all.SelectMany(static entities => entities.SelectMany(static e => e.BaseTypes)).Distinct().OrderBy(static t => t, StringComparer.Ordinal).ToImmutableArray()));

        // HookClassAnalyzer reports LMG009 and LMG038 for the project's own hooks; an analyzer does not see what the
        // generator reads from the listings, so the generator reports them for referenced hooks, by the same rules and
        // against the entities of every marked context, as the analyzer does. The listing is in a compiled assembly, so
        // it has no location. A referenced source for a type unrelated to every entity is not reported, as no other
        // referenced hook is: a hook library may serve several contexts, so the startup check logs it as unused.
        context.RegisterSourceOutput(
            referencedHooks.Combine(allEntities).Combine(allEntityBaseTypes),
            static (output, input) =>
            {
                var ((referencedHookModels, entityTypes), baseTypes) = input;
                var entities = new HashSet<string>(entityTypes, StringComparer.Ordinal);
                var bases = new HashSet<string>(baseTypes, StringComparer.Ordinal);
                foreach (var referenced in referencedHookModels)
                {
                    foreach (var implementation in referenced.Hook!.Implementations)
                    {
                        if (implementation.Kind == HookKind.QuerySource)
                        {
                            if (!entities.Contains(implementation.Argument)
                                && (bases.Contains(implementation.Argument) || implementation.ArgumentBaseClasses.Any(entities.Contains)))
                            {
                                output.ReportDiagnostic(Diagnostic.Create(
                                    Analyzers.DiagnosticDescriptors.QuerySourceNotOnEntity,
                                    Location.None,
                                    SourceText.WithoutGlobal(referenced.Type),
                                    SourceText.WithoutGlobal(implementation.Argument)));
                            }
                        }
                        else if (!DerivedTypeRule.AppliesToDerivedType(implementation.Kind)
                            && DerivedTypeRule.DerivesFromEntity(implementation.Argument, implementation.ArgumentBaseClasses, entities))
                        {
                            output.ReportDiagnostic(Diagnostic.Create(
                                Analyzers.DiagnosticDescriptors.HookOnDerivedType,
                                Location.None,
                                SourceText.WithoutGlobal(referenced.Type),
                                referenced.Assembly,
                                "I" + implementation.Kind,
                                SourceText.WithoutGlobal(implementation.Argument)));
                        }
                    }
                }
            });

        // HookClassAnalyzer reports LMG036 when two of the project's own classes are sources for one entity; the
        // generator reports it when at least one of them comes from a referenced assembly, naming each with its
        // assembly. Local classes come first, as they are registered first.
        var assemblyName = context.CompilationProvider.Select(static (compilation, _) => compilation.AssemblyName ?? string.Empty);
        context.RegisterSourceOutput(
            hooks.Combine(referencedHooks).Combine(allEntities).Combine(assemblyName),
            static (output, input) =>
            {
                var (((localHooks, referencedHookModels), entityTypes), assembly) = input;
                var entities = new HashSet<string>(entityTypes, StringComparer.Ordinal);
                var sources = localHooks.Select(h => (Hook: h, Assembly: assembly, Referenced: false))
                    .Concat(referencedHookModels.Select(static r => (Hook: r.Hook!, r.Assembly, Referenced: true)))
                    .SelectMany(s => s.Hook.Implementations
                        .Where(i => i.Kind == HookKind.QuerySource && entities.Contains(i.Argument))
                        .Select(i => (Entity: i.Argument, s.Hook.Type, s.Assembly, s.Referenced)));
                foreach (var entity in sources.GroupBy(static s => s.Entity, StringComparer.Ordinal).OrderBy(static g => g.Key, StringComparer.Ordinal))
                {
                    var all = entity.ToList();
                    if (all.Count > 1 && all.Any(static s => s.Referenced))
                    {
                        output.ReportDiagnostic(Diagnostic.Create(
                            Analyzers.DiagnosticDescriptors.MoreThanOneQuerySource,
                            Location.None,
                            SourceText.WithoutGlobal(entity.Key),
                            string.Join(", ", all.Select(static s => $"'{SourceText.WithoutGlobal(s.Type)}' in assembly '{s.Assembly}'"))));
                    }
                }
            });

        // A project without a marked context lists its hook and caller context classes in an assembly attribute, which
        // the generator of the context's project reads. Only the listed names feed the output, so that an edit to a hook
        // body leaves it cached. A marked context counts even when it gets no wiring; like the contexts above, and like
        // ProjectWithoutContextAnalyzer, only a class declaration counts, not a record.
        var hasMarkedContext = context.SyntaxProvider.ForAttributeWithMetadataName(
            KnownNames.ApiContextAttribute,
            static (node, _) => node is ClassDeclarationSyntax,
            static (attributed, _) => !((INamedTypeSymbol)attributed.TargetSymbol).IsOpenGeneric())
            .Where(static marked => marked)
            .Collect()
            .Select(static (all, _) => !all.IsEmpty);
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

        // The adapters' registration methods depend on the table and the adapters present only, so that an edit to a
        // hook leaves them cached.
        var adapters = context.CompilationProvider
            .Select(static (compilation, _) => new AdapterPresence(
                compilation.GetTypeByMetadataName(AdapterEmitter.ODataMarker) is not null,
                compilation.GetTypeByMetadataName(AdapterEmitter.GraphQLMarker) is not null));
        context.RegisterSourceOutput(
            contexts.Select(static (marked, _) => marked.Table).Combine(adapters),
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
    /// Reads the hook-table model and the entity table of a context. Both are read in the one transform, so that the
    /// pipeline step that holds them stays equatable and an edit elsewhere leaves it cached.
    /// </summary>
    private static (ContextModel Context, EntityTableModel Table)? ReadContext(INamedTypeSymbol context, Compilation compilation)
    {
        if (!ModelReader.GetsGeneratedCode(context) || EntityTableReader.Read(context, compilation) is not { } table)
        {
            return null;
        }

        var entities = ModelReader.ExposedEntities(context, out var entityTypes)
            .Select(s => new EntityModel(
                s.SetName,
                s.Entity.FullName(),
                new EquatableArray<string>(BaseTypes(s.Entity).ToImmutableArray()),
                new EquatableArray<NavigationModel>(ModelReader.Navigations(s.Entity, entityTypes).ToImmutableArray())))
            .ToImmutableArray();
        var model = new ContextModel(
            context.ContainingNamespace.IsGlobalNamespace ? null : context.ContainingNamespace.ToDisplayString(),
            context.GeneratedBaseName(),
            context.FullName(),
            context.IsPublicEverywhere(),
            new EquatableArray<EntityModel>(entities),
            context.ConfiguresApi());
        return (model, table);
    }

    // System.Object is included, so a hook written against object is registered on every exposed entity.
    private static IEnumerable<string> BaseTypes(INamedTypeSymbol entity)
    {
        for (var current = entity.BaseType; current is not null; current = current.BaseType)
        {
            yield return current.FullName();
        }

        foreach (var implemented in entity.AllInterfaces)
        {
            yield return implemented.FullName();
        }
    }

    /// <summary>
    /// Reads the classes every referenced assembly built against the core library lists in its <c>LittleMonkeyGeneHooks</c> attribute, ordered by name
    /// and then by the assembly that lists them. A listed type that does not resolve, or is no longer a hook or caller
    /// context class the context's project can register, is kept without a model, for LMG035.
    /// </summary>
    private static EquatableArray<ReferencedClass> ReadReferenced(Compilation compilation, CancellationToken cancellationToken)
        => new(ReferencedListings.Read(compilation, cancellationToken)
            .Select(static listed => ReferencedListings.IsRegistrable(listed.Type)
                ? new ReferencedClass(listed.Type.FullName(), listed.Assembly.Identity.Name, ReadHook(listed.Type), ModelReader.ReadCallerContext(listed.Type))
                : new ReferencedClass(listed.Type.ToDisplayString(), listed.Assembly.Identity.Name, null, null))
            .Distinct()
            .OrderBy(static r => r.Type, StringComparer.Ordinal)
            .ThenBy(static r => r.Assembly, StringComparer.Ordinal)
            .ToImmutableArray());

    /// <summary>
    /// Appends to the local models the referenced ones whose class is not already there, so that a class reachable twice
    /// is registered once, as the first.
    /// </summary>
    private static ImmutableArray<T> Merge<T>(IEnumerable<T> local, IEnumerable<T> referenced, Func<T, string> type)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return [.. local.Concat(referenced).Where(m => seen.Add(type(m)))];
    }

    private static ClassModels ReadClass(INamedTypeSymbol type, Compilation compilation)
        => new(
            ReadHook(type),
            ModelReader.ReadCallerContext(type),
            OperationReader.Read(type, compilation),
            type.IsListableFromOtherProject() ? type.FullName() : null);

    private static HookModel? ReadHook(INamedTypeSymbol type)
    {
        if (!type.IsRegistrableHook())
        {
            return null;
        }

        var implementations = type.HookInterfaces()
            .Select(h => new HookImplementation(h.Kind, h.Argument.FullName(), new EquatableArray<string>(h.Argument.BaseClassNames().ToImmutableArray())))
            .Distinct()
            .OrderBy(h => h.Kind)
            .ThenBy(h => h.Argument, StringComparer.Ordinal)
            .ToImmutableArray();
        if (implementations.IsEmpty)
        {
            return null;
        }

        var order = 0;
        foreach (var attribute in type.GetAttributes())
        {
            if (attribute.AttributeClass is { Name: KnownNames.HookOrderAttribute } attributeClass
                && attributeClass.ContainingNamespace.ToDisplayString() == KnownNames.Namespace
                && attribute.ConstructorArguments.Length == 1
                && attribute.ConstructorArguments[0].Value is int value)
            {
                order = value;
            }
        }

        var scopedFor = type.ScopedFor().Select(t => t.FullName()).OrderBy(n => n, StringComparer.Ordinal).ToImmutableArray();
        return new HookModel(type.FullName(), order, new EquatableArray<HookImplementation>(implementations), new EquatableArray<string>(scopedFor));
    }
}
