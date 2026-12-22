using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace LittleMonkeyGene.Generators.Analyzers;

/// <summary>
/// Reports hook classes that would be ignored, cannot be registered, or would misbehave at run time.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class HookClassAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
    [
        DiagnosticDescriptors.HookForUnknownEntity,
        DiagnosticDescriptors.ScopeWithoutEffect,
        DiagnosticDescriptors.HookCannotBeRegistered,
        DiagnosticDescriptors.SyncAndAsyncFilter,
        DiagnosticDescriptors.HookTakesDbContext,
        DiagnosticDescriptors.HookOnDerivedType,
        DiagnosticDescriptors.HookNotAccessible,
        DiagnosticDescriptors.GenericContext,
        DiagnosticDescriptors.ContextNotAccessible,
        DiagnosticDescriptors.HookTakesServiceProvider,
        DiagnosticDescriptors.TakesHttpContextAccessor,
        DiagnosticDescriptors.MoreThanOneQuerySource,
        DiagnosticDescriptors.QuerySourceNotOnEntity,
        DiagnosticDescriptors.ReferencedHookUnavailable,
    ];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterCompilationStartAction(static start =>
        {
            var hooks = new ConcurrentBag<INamedTypeSymbol>();
            start.RegisterSymbolAction(symbol => AnalyzeType(symbol, hooks), SymbolKind.NamedType);
            start.RegisterCompilationEndAction(end => AnalyzeEntities(end, hooks));
        });
    }

    /// <summary>
    /// Reports constructor parameters that hide dependencies or bypass the current operation; shared with the
    /// caller context analyzer. The advice is worded for the kind of class.
    /// </summary>
    internal static void AnalyzeConstructors(SymbolAnalysisContext context, INamedTypeSymbol type, Location location, ConstructorOwner owner)
    {
        foreach (var constructor in type.InstanceConstructors)
        {
            foreach (var parameter in constructor.Parameters)
            {
                var syntax = parameter.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(context.CancellationToken);
                var parameterLocation = syntax?.GetLocation() ?? location;
                if (parameter.Type.ToDisplayString() == KnownNames.DbContext || parameter.Type.DerivesFrom(KnownNames.DbContext))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        DiagnosticDescriptors.HookTakesDbContext,
                        parameterLocation,
                        DiagnosticDescriptors.DbContextAdvice(owner, type.Name, parameter.Type.Name)));
                }
                else if (parameter.Type.ToDisplayString() == KnownNames.ServiceProvider
                    || parameter.Type.AllInterfaces.Any(i => i.ToDisplayString() == KnownNames.ServiceProvider))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        DiagnosticDescriptors.HookTakesServiceProvider,
                        parameterLocation,
                        DiagnosticDescriptors.ServiceProviderAdvice(owner, type.Name, parameter.Type.Name)));
                }
                else if (parameter.Type.ToDisplayString() == KnownNames.HttpContextAccessor)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        DiagnosticDescriptors.TakesHttpContextAccessor,
                        parameterLocation,
                        type.Name));
                }
            }
        }
    }

    private static void AnalyzeType(SymbolAnalysisContext context, ConcurrentBag<INamedTypeSymbol> hooks)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (CoreTypes.IsApiContext(type))
        {
            if (type.IsOpenGeneric())
            {
                context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.GenericContext, type.Locations[0], type.Name));
            }
            else if (!type.IsAccessibleFromAssembly())
            {
                context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.ContextNotAccessible, type.Locations[0], type.Name));
            }
        }

        if (type.TypeKind is not (TypeKind.Class or TypeKind.Struct))
        {
            return;
        }

        var implemented = type.HookInterfaces().ToList();
        var scopedFor = type.ScopedFor().ToList();

        // An operation class has its constructor checked once, with the operation's advice, even when it is a hook too.
        var isOperation = type.OperationInterfaces().Any();
        if (isOperation)
        {
            AnalyzeConstructors(context, type, type.Locations[0], ConstructorOwner.Operation);
        }

        if (implemented.Count == 0 && scopedFor.Count == 0)
        {
            return;
        }

        var location = type.Locations[0];
        foreach (var entity in scopedFor)
        {
            if (!implemented.Any(h => h.Kind is HookKind.Filter or HookKind.AsyncFilter && SymbolEqualityComparer.Default.Equals(h.Argument, entity)))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.ScopeWithoutEffect,
                    location,
                    type.Name,
                    entity.Name,
                    "but is not a filter for it"));
            }
        }

        if (implemented.Count == 0)
        {
            return;
        }

        // LMG005 words the structural faults; accessibility has its own rule, LMG010, so a struct that is also private
        // gets both.
        var reason = Wiring.Faults(type).Select(static f => Reason(f)).FirstOrDefault(static r => r is not null);
        if (reason is not null)
        {
            context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.HookCannotBeRegistered, location, type.Name, reason));
        }

        if (!type.IsAccessibleFromAssembly())
        {
            context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.HookNotAccessible, location, type.Name));
        }

        foreach (var filter in implemented.Where(h => h.Kind == HookKind.Filter))
        {
            if (implemented.Any(h => h.Kind == HookKind.AsyncFilter && SymbolEqualityComparer.Default.Equals(h.Argument, filter.Argument)))
            {
                context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.SyncAndAsyncFilter, location, type.Name, filter.Argument.Name));
            }
        }

        if (!isOperation)
        {
            AnalyzeConstructors(context, type, location, ConstructorOwner.Hook);
        }

        hooks.Add(type);
    }

    /// <summary>
    /// Words a structural fault for LMG005, or returns <see langword="null"/> for one the rule does not name.
    /// Accessibility is not among them: LMG010 reports it.
    /// </summary>
    private static string? Reason(WiringFault fault)
        => fault switch
        {
            WiringFault.Struct => "a struct",
            WiringFault.Abstract => "abstract",
            WiringFault.Generic => "generic",
            _ => null,
        };

    private static void AnalyzeEntities(CompilationAnalysisContext context, ConcurrentBag<INamedTypeSymbol> hooks)
    {
        // The entities are those the generator wires: of the marked contexts that get generated code. Without one in
        // this project, generic and non-nameable contexts included, there is nothing to compare hooks against.
        var hierarchy = EntityHierarchy.For(context.Compilation);
        if (hierarchy.Contexts.Count == 0)
        {
            return;
        }

        var entities = hierarchy.Entities;

        // Object is among the base types here, unlike in IsEntityLike: a hook on object applies to every entity.
        var baseTypes = new HashSet<ITypeSymbol>(
            entities.OfType<INamedTypeSymbol>().SelectMany(EntityHierarchy.BaseTypesIncludingObject),
            SymbolEqualityComparer.Default);

        // By full name, as the generator compares the hooks referenced assemblies list.
        var entityNames = hierarchy.EntityNames;
        var assembly = context.Compilation.AssemblyName ?? string.Empty;
        var sources = new Dictionary<ITypeSymbol, List<INamedTypeSymbol>>(SymbolEqualityComparer.Default);
        foreach (var hook in hooks)
        {
            foreach (var (kind, argument) in hook.HookInterfaces())
            {
                // An operation is authorized through IAuthorize of its class.
                if (kind == HookKind.Authorize && argument is INamedTypeSymbol operation && operation.OperationInterfaces().Any())
                {
                    continue;
                }

                // A type can be an entity and the base of another entity at the same time; both are applied.
                var isEntity = entities.Contains(argument);

                // A source is registered on the entity type itself only (Emitter.Registration): one on a base type, an
                // interface, a derived type or any other type is never applied, so LMG038 reports it in place of
                // LMG009 or LMG001. Only the project's own sources are reported: a referenced one may be meant for
                // another context, so the generator leaves it to the startup check's log of unused referenced hooks.
                // A class that cannot be registered at all (abstract, generic, static) already has LMG005 and is
                // neither reported again nor counted as a source.
                if (kind == HookKind.QuerySource)
                {
                    if (!hook.IsRegistrableHook())
                    {
                        continue;
                    }

                    if (!isEntity)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            DiagnosticDescriptors.QuerySourceNotOnEntity,
                            hook.Locations[0],
                            hook.Name,
                            argument.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
                    }
                    else
                    {
                        if (!sources.TryGetValue(argument, out var list))
                        {
                            sources[argument] = list = [];
                        }

                        list.Add(hook);
                    }

                    continue;
                }

                // DerivedTypeRule mirrors Emitter.Registration's ArgumentBaseClasses.Contains(entity.Type), and
                // AnalyzeReferenced applies it to referenced hooks, so change the rule there. A type that derives from an entity
                // and is also the base of another entity (Mammal between the sets of Animal and Dog) gets base
                // registrations on the derived entity's set, but a Mammal written through the base entity's set skips any
                // kind but a filter, so that is reported too.
                var derivesFromEntity = DerivedTypeRule.DerivesFromEntity(argument.FullName(), argument.BaseClassNames(), entityNames);
                if (derivesFromEntity && !DerivedTypeRule.AppliesToDerivedType(kind))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        DiagnosticDescriptors.HookOnDerivedType,
                        hook.Locations[0],
                        hook.Name,
                        assembly,
                        "I" + kind,
                        argument.Name));
                }
                else if (!isEntity && !derivesFromEntity && !baseTypes.Contains(argument))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        DiagnosticDescriptors.HookForUnknownEntity,
                        hook.Locations[0],
                        hook.Name,
                        argument.Name));
                }
            }
        }

        foreach (var pair in sources.Where(static p => p.Value.Count > 1))
        {
            // Namespace-qualified, as the generator names them, so that two classes of the same name are told apart.
            var names = string.Join(", ", pair.Value.Select(static h => "'" + h.ToDisplayString() + "'").OrderBy(static n => n, StringComparer.Ordinal));
            foreach (var hook in pair.Value)
            {
                context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.MoreThanOneQuerySource, hook.Locations[0], pair.Key.ToDisplayString(), names));
            }
        }

        AnalyzeReferenced(context, hooks, entityNames);
    }

    /// <summary>
    /// Reports what is wrong with the classes referenced assemblies list, read as the generator wires them: a stale
    /// listing (LMG035), a referenced hook on a type derived from an entity (LMG009), and more than one source for an
    /// entity when at least one is referenced (LMG036). A listing is in a compiled assembly, so these have no location,
    /// and they name types with their namespaces and assemblies. A referenced source gets no LMG009 or LMG038: one
    /// whose type is not an exposed entity here may be meant for another context, where it is one, so it is not
    /// registered and the startup check logs it as unused, as it does any referenced hook that matches no entity.
    /// </summary>
    private static void AnalyzeReferenced(CompilationAnalysisContext context, IEnumerable<INamedTypeSymbol> hooks, HashSet<string> entityNames)
    {
        var referenced = ReferencedClasses.For(context.Compilation, context.CancellationToken);

        // Every stale listing, so that a type listed by two assemblies names both.
        foreach (var stale in referenced.Listed.Where(static l => !l.IsRegistrable))
        {
            context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.ReferencedHookUnavailable, Location.None, stale.Name, stale.Assembly));
        }

        // The project's own hooks and the referenced ones that are not local, as the generator registers them.
        var localHooks = hooks
            .Select(ModelReader.ReadHook)
            .OfType<HookModel>()
            .Distinct()
            .OrderBy(static h => h.Type, StringComparer.Ordinal)
            .ToList();
        var referencedHooks = referenced.NotDeclaredLocally(localHooks.Select(static h => h.Type))
            .Where(static l => l.IsRegistrable)
            .Select(static l => (Hook: ModelReader.ReadHook(l.Type), l.Assembly))
            .Where(static r => r.Hook is not null)
            .Select(static r => (Hook: r.Hook!, r.Assembly))
            .ToList();

        foreach (var (hook, assembly) in referencedHooks)
        {
            foreach (var implementation in hook.Implementations)
            {
                if (implementation.Kind != HookKind.QuerySource
                    && !DerivedTypeRule.AppliesToDerivedType(implementation.Kind)
                    && DerivedTypeRule.DerivesFromEntity(implementation.Argument, implementation.ArgumentBaseClasses, entityNames))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        DiagnosticDescriptors.HookOnDerivedType,
                        Location.None,
                        SourceText.WithoutGlobal(hook.Type),
                        assembly,
                        "I" + implementation.Kind,
                        SourceText.WithoutGlobal(implementation.Argument)));
                }
            }
        }

        // Local sources come first, as they are registered first; the project's own sources alone are reported above,
        // at each of them.
        var localAssembly = context.Compilation.AssemblyName ?? string.Empty;
        var sources = localHooks.Select(h => (Hook: h, Assembly: localAssembly, Referenced: false))
            .Concat(referencedHooks.Select(static r => (r.Hook, r.Assembly, Referenced: true)))
            .SelectMany(s => s.Hook.Implementations
                .Where(i => i.Kind == HookKind.QuerySource && entityNames.Contains(i.Argument))
                .Select(i => (Entity: i.Argument, s.Hook.Type, s.Assembly, s.Referenced)));
        foreach (var entity in sources.GroupBy(static s => s.Entity, StringComparer.Ordinal).OrderBy(static g => g.Key, StringComparer.Ordinal))
        {
            var all = entity.ToList();
            if (all.Count > 1 && all.Any(static s => s.Referenced))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.MoreThanOneQuerySource,
                    Location.None,
                    SourceText.WithoutGlobal(entity.Key),
                    string.Join(", ", all.Select(static s => $"'{SourceText.WithoutGlobal(s.Type)}' in assembly '{s.Assembly}'"))));
            }
        }
    }
}
