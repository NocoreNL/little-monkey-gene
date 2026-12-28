using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace LittleMonkeyGene.Generators;

/// <summary>
/// Reads what the generator and the analyzers share from the symbols of a marked context: its exposed entities, their
/// navigations and the caller context classes, so that they agree on the model. <see cref="ContextReader"/> builds the
/// generator's model of a context from these.
/// </summary>
internal static class ModelReader
{
    /// <summary>
    /// The prefix of a context a listed class names that is another type in the context's project (<see cref="Contexts"/>).
    /// </summary>
    internal const string OtherContextPrefix = "<other>";

    /// <summary>
    /// Tells whether generated code can name a marked context, so that the generator emits code for it. Generated code
    /// cannot name an open generic context (LMG011), nor one that is private, protected or file-local, itself or a type
    /// it is nested in (LMG019); <c>HookClassAnalyzer</c> reports both. The generator asks this once per context, so
    /// that it writes <c>Add{Context}Api</c> for exactly the contexts whose adapter registrations call it.
    /// </summary>
    internal static bool GetsGeneratedCode(INamedTypeSymbol context)
        => Wiring.CanName(context);

    /// <summary>
    /// Lists the entities a context exposes, one per entity type (the first set that names it), ordered by set name,
    /// together with every entity type of the context.
    /// </summary>
    internal static ImmutableArray<(string SetName, INamedTypeSymbol Entity)> ExposedEntities(INamedTypeSymbol context, out HashSet<ITypeSymbol> entityTypes)
    {
        var sets = context.EntitySets().ToList();
        entityTypes = new HashSet<ITypeSymbol>(sets.Select(s => (ITypeSymbol)s.Entity), SymbolEqualityComparer.Default);
        return sets
            .GroupBy(s => s.Entity, SymbolEqualityComparer.Default)
            .Select(g => g.First())
            .OrderBy(e => e.SetName, StringComparer.Ordinal)
            .ToImmutableArray();
    }

    /// <summary>
    /// Lists the public navigations of an entity to other entity types of the context, by name.
    /// </summary>
    internal static IEnumerable<NavigationModel> Navigations(INamedTypeSymbol entity, HashSet<ITypeSymbol> entityTypes)
    {
        var found = new List<NavigationModel>();
        foreach (var property in CandidateProperties(entity))
        {
            if (entityTypes.Contains(property.Type.WithNullableAnnotation(NullableAnnotation.None)))
            {
                found.Add(new NavigationModel(property.Name, property.Type.WithNullableAnnotation(NullableAnnotation.None).FullName(), IsCollection: false));
            }
            else if (ElementType(property.Type) is { } element && entityTypes.Contains(element))
            {
                found.Add(new NavigationModel(property.Name, element.FullName(), IsCollection: true));
            }
        }

        return found.OrderBy(n => n.Name, StringComparer.Ordinal);
    }

    /// <summary>
    /// Lists the properties of an entity, its own and inherited, that can be navigations: instance, non-indexer, public
    /// and not <c>[NotMapped]</c>. A property hidden by another of the same name in a derived type is not listed.
    /// </summary>
    internal static IEnumerable<IPropertySymbol> CandidateProperties(INamedTypeSymbol entity)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (INamedTypeSymbol? current = entity; current is not null; current = current.BaseType)
        {
            foreach (var member in current.GetMembers())
            {
                // Every name counts as seen, whatever its accessibility: a non-public property that hides a public one
                // would bind instead of it in generated code.
                if (member is IPropertySymbol { IsStatic: false, IsIndexer: false } property
                    && seen.Add(property.Name)
                    && property.DeclaredAccessibility == Accessibility.Public
                    && !property.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() == KnownNames.NotMappedAttribute))
                {
                    yield return property;
                }
            }
        }
    }

    /// <summary>
    /// Tells whether a type is an entity type of the context or a collection of one: the types of navigations.
    /// </summary>
    internal static bool IsEntityOrEntityCollection(ITypeSymbol type, HashSet<ITypeSymbol> entityTypes)
        => entityTypes.Contains(type.WithNullableAnnotation(NullableAnnotation.None))
            || (ElementType(type) is { } element && entityTypes.Contains(element));

    /// <summary>
    /// Reads a hook class, or returns <see langword="null"/> if the type is not one the generator registers: its hook
    /// interfaces, its order and the entities it declares a scope for. The generator reads the project's own hooks and
    /// those referenced assemblies list with it, and <c>HookClassAnalyzer</c> reads both alike for LMG009 and LMG036.
    /// </summary>
    /// <param name="type">The class.</param>
    /// <param name="keep">
    /// Tells which of the types the class names are read: a listed class leaves out those that the context's project
    /// names as another type (LMG039). <see langword="null"/> reads all.
    /// </param>
    /// <param name="isOwnContext">
    /// Tells which of the contexts the class names are the context project's own types (<see cref="Contexts"/>).
    /// <see langword="null"/> takes all as its own.
    /// </param>
    internal static HookModel? ReadHook(INamedTypeSymbol type, Func<ITypeSymbol, bool>? keep = null, Func<ITypeSymbol, bool>? isOwnContext = null)
    {
        if (!type.IsRegistrableHook())
        {
            return null;
        }

        keep ??= static _ => true;
        var implementations = type.HookInterfaces()
            .Where(h => keep(h.Argument))
            .Select(h => new HookImplementation(h.Kind, h.Argument.FullName(), new EquatableArray<string>(h.Argument.BaseClasses().Where(keep).Select(static b => b.FullName()).ToImmutableArray())))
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
            if (CoreTypes.IsCore(attribute.AttributeClass, KnownNames.HookOrderAttribute)
                && attribute.ConstructorArguments.Length == 1
                && attribute.ConstructorArguments[0].Value is int value)
            {
                order = value;
            }
        }

        var scopedFor = type.ScopedFor().Where(keep).Select(t => t.FullName()).OrderBy(n => n, StringComparer.Ordinal).ToImmutableArray();
        return new HookModel(type.FullName(), order, new EquatableArray<HookImplementation>(implementations), new EquatableArray<string>(scopedFor), Contexts(type, isOwnContext));
    }

    /// <summary>
    /// Reads a caller context class, or returns <see langword="null"/> if the type is not one the generator registers.
    /// </summary>
    /// <param name="type">The class.</param>
    /// <param name="keep">
    /// Tells which value types are read: a listed class leaves out those that the context's project names as another
    /// type (LMG039). <see langword="null"/> reads all.
    /// </param>
    /// <param name="isOwnContext">
    /// Tells which of the contexts the class names are the context project's own types (<see cref="Contexts"/>).
    /// <see langword="null"/> takes all as its own.
    /// </param>
    internal static CallerContextModel? ReadCallerContext(INamedTypeSymbol type, Func<ITypeSymbol, bool>? keep = null, Func<ITypeSymbol, bool>? isOwnContext = null)
    {
        if (!type.IsRegistrableCallerContext())
        {
            return null;
        }

        keep ??= static _ => true;
        var kept = type.CallerContextValues().Where(keep).ToList();
        if (kept.Count == 0)
        {
            return null;
        }

        var found = kept
            .Select(v => (Name: v.FullName(), IsPublic: v.IsPublicEverywhere()))
            .Distinct()
            .OrderBy(v => v.Name, StringComparer.Ordinal)
            .ToImmutableArray();
        var values = found.Select(v => v.Name).ToImmutableArray();
        var nonPublic = found.Where(v => !v.IsPublic).Select(v => v.Name).ToImmutableArray();
        var principals = kept
            .Where(static v => v.DerivesFrom(KnownNames.ClaimsPrincipal))
            .Select(static v => v.FullName())
            .Distinct()
            .OrderBy(static n => n, StringComparer.Ordinal)
            .ToImmutableArray();

        return new CallerContextModel(
            type.FullName(),
            new EquatableArray<string>(values),
            new EquatableArray<string>(nonPublic),
            new EquatableArray<string>(principals),
            type.IsOptionalCallerContext(),
            Contexts(type, isOwnContext));
    }

    /// <summary>
    /// Reads the contexts a class is limited to with <c>IForContext&lt;TContext&gt;</c>: fully qualified, with
    /// <c>global::</c>, as a context's <see cref="ContextModel.Type"/> is written, distinct and ordered by name; empty
    /// when the class names none, which <see cref="ContextLimits.Applies"/> takes for every context.
    /// </summary>
    /// <param name="type">The class.</param>
    /// <param name="isOwnContext">
    /// Tells whether a named context is the context project's own type. A listed class may name a type of its own
    /// assembly that the context's project names as another type of the same name (LMG039); such a context is written
    /// with the prefix <see cref="OtherContextPrefix"/>, a name no context of the project has, so that the class applies
    /// to none of them, rather than to the local type of that name or, with the argument dropped, to every context.
    /// <see langword="null"/> takes all as the project's own.
    /// </param>
    /// <returns>The contexts the class is limited to.</returns>
    internal static EquatableArray<string> Contexts(INamedTypeSymbol type, Func<ITypeSymbol, bool>? isOwnContext = null)
        => new(
            type.ForContexts()
                .Select(c => isOwnContext is null || isOwnContext(c) ? c.FullName() : OtherContextPrefix + c.FullName())
                .Distinct()
                .OrderBy(static n => n, StringComparer.Ordinal)
                .ToImmutableArray());

    /// <summary>
    /// Tells whether a caller value type gets a typed overload: every type but a <c>ClaimsPrincipal</c> or a type
    /// derived from it, which can only throw at run time (LMG015).
    /// </summary>
    internal static bool HasTypedOverload(CallerContextModel caller, string valueType)
        => valueType != "global::" + KnownNames.ClaimsPrincipal && !caller.PrincipalValueTypes.Contains(valueType);

    /// <summary>
    /// Returns the element type of a generic collection type with one type argument, or <see langword="null"/>.
    /// </summary>
    internal static ITypeSymbol? ElementType(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol { TypeArguments.Length: 1 } named)
        {
            return null;
        }

        var element = named.TypeArguments[0];
        foreach (var candidate in named.AllInterfaces.Concat([named]))
        {
            if (candidate.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T
                && SymbolEqualityComparer.Default.Equals(candidate.TypeArguments[0], element))
            {
                return element;
            }
        }

        return null;
    }
}
