using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace LittleMonkeyGene.Generators;

/// <summary>
/// Reads a marked database context, once, into the one model every output of the context is written from: the hook
/// table's entities with their base types and navigations, and the entity table's properties and constructibility.
/// </summary>
internal static class ContextReader
{
    private const string SetsRequiredMembersAttribute = "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute";
    private const string ObsoleteAttribute = "System.ObsoleteAttribute";

    private static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    /// <summary>
    /// Reads a context from one of its declarations. The entities come from the context; the namespace of the generated
    /// code, its accessibility and the type whose <c>ConfigureApi</c> is called come from the declaration.
    /// </summary>
    /// <param name="context">The declared context.</param>
    /// <param name="declaration">
    /// The type that carries the attribute: the context itself for <c>[ApiContext]</c>, or the API class for
    /// <c>[ApiContext&lt;TContext&gt;]</c>, which may be <see langword="static"/>.
    /// </param>
    /// <param name="compilation">The compilation the declaration belongs to.</param>
    /// <returns>The model, or <see langword="null"/> if the drop rule refuses the declaration (<see cref="ContextDeclarations.Fault"/>).</returns>
    internal static ContextModel? Read(INamedTypeSymbol context, INamedTypeSymbol declaration, Compilation compilation)
    {
        if (ContextDeclarations.Fault(declaration, compilation) != DeclarationFault.None)
        {
            return null;
        }

        // The base types keep System.Object, so a hook written against object is registered on every exposed entity.
        // They are read per entity, not from EntityHierarchy.For, so that an edit to a context walks no other type.
        var entities = ModelReader.ExposedEntities(context, out var entityTypes)
            .Select(s => new EntityModel(
                s.SetName,
                s.Entity.FullName(),
                new EquatableArray<string>(EntityHierarchy.BaseTypesIncludingObject(s.Entity).Select(static t => t.FullName()).ToImmutableArray()),
                new EquatableArray<NavigationModel>(ModelReader.Navigations(s.Entity, entityTypes).ToImmutableArray()),
                NotCreatableBecause(s.Entity, compilation),
                new EquatableArray<PropertyModel>(Properties(s.Entity, entityTypes, compilation))))
            .ToImmutableArray();
        var isContext = SymbolEqualityComparer.Default.Equals(declaration, context);

        // A context that still implements IConfigureApi for itself under an API class is not called (LMG037).
        var configuredBy = declaration.ConfiguresApi(context, out _) ? declaration.FullName() : null;
        return new ContextModel(
            declaration.ContainingNamespace.IsGlobalNamespace ? null : declaration.ContainingNamespace.ToDisplayString(),
            context.GeneratedBaseName(),
            context.FullName(),
            context.IsPublicEverywhere() && declaration.IsPublicEverywhere(),
            new EquatableArray<EntityModel>(entities),
            configuredBy,
            isContext ? null : declaration.FullName());
    }

    /// <summary>
    /// Tells why generated code cannot write <c>new T()</c> for an entity type, or returns <see langword="null"/> if it can.
    /// </summary>
    private static string? NotCreatableBecause(INamedTypeSymbol entity, Compilation compilation)
    {
        if (entity.IsAbstract)
        {
            return "the type is abstract.";
        }

        var constructor = entity.InstanceConstructors.FirstOrDefault(c =>
            c.Parameters.All(static p => p.IsOptional || p.IsParams)
            && compilation.IsSymbolAccessibleWithin(c, compilation.Assembly)
            && !IsObsoleteError(c));
        if (constructor is null)
        {
            return "the type has no accessible parameterless constructor.";
        }

        var setsRequiredMembers = constructor.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() == SetsRequiredMembersAttribute);
        if (!setsRequiredMembers && HasRequiredMembers(entity))
        {
            return "the type has required members.";
        }

        return null;
    }

    private static bool HasRequiredMembers(INamedTypeSymbol entity)
    {
        for (INamedTypeSymbol? current = entity; current is not null; current = current.BaseType)
        {
            if (current.GetMembers().Any(static m => m is IPropertySymbol { IsRequired: true } or IFieldSymbol { IsRequired: true }))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Lists the properties of an entity that get a descriptor: public instance properties with a public getter whose
    /// type generated code can name in a lambda, other than navigations. Base class properties come first; a property
    /// hidden by one of the same name in a derived class is described once, as the derived class declares it, and not at
    /// all if that declaration is not public.
    /// </summary>
    private static ImmutableArray<PropertyModel> Properties(INamedTypeSymbol entity, HashSet<ITypeSymbol> entityTypes, Compilation compilation)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var levels = new List<List<PropertyModel>>();
        for (INamedTypeSymbol? current = entity; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
        {
            var level = new List<PropertyModel>();
            foreach (var member in current.GetMembers())
            {
                // Every name counts as seen, whatever its accessibility: a non-public property that hides a public one
                // would bind instead of it in generated code, so the name is not described at all.
                if (member is IPropertySymbol { IsStatic: false, IsIndexer: false } property
                    && seen.Add(property.Name)
                    && property.DeclaredAccessibility == Accessibility.Public
                    && IsDescribable(property, entityTypes, compilation))
                {
                    level.Add(new PropertyModel(
                        property.Name,
                        property.Type.ToDisplayString(TypeFormat),
                        Accessor(property, static p => p.SetMethod) is { DeclaredAccessibility: Accessibility.Public, IsInitOnly: false }));
                }
            }

            levels.Add(level);
        }

        levels.Reverse();
        return levels.SelectMany(static l => l).ToImmutableArray();
    }

    private static bool IsDescribable(IPropertySymbol property, HashSet<ITypeSymbol> entityTypes, Compilation compilation)
        => Accessor(property, static p => p.GetMethod) is { DeclaredAccessibility: Accessibility.Public }
            && !property.ReturnsByRef
            && !property.ReturnsByRefReadonly
            && !property.Type.IsRefLikeType
            && property.Type.TypeKind is not (TypeKind.Pointer or TypeKind.FunctionPointer or TypeKind.Dynamic or TypeKind.Error)
            && !IsObsoleteError(property)
            && compilation.IsSymbolAccessibleWithin(property.Type, compilation.Assembly)
            && !ModelReader.IsEntityOrEntityCollection(property.Type, entityTypes);

    /// <summary>
    /// Finds an accessor of a property, through the properties it overrides: an override may declare only one.
    /// </summary>
    private static IMethodSymbol? Accessor(IPropertySymbol property, Func<IPropertySymbol, IMethodSymbol?> accessor)
    {
        for (IPropertySymbol? current = property; current is not null; current = current.OverriddenProperty)
        {
            if (accessor(current) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static bool IsObsoleteError(ISymbol symbol)
        => symbol.GetAttributes().Any(static a =>
            a.AttributeClass?.ToDisplayString() == ObsoleteAttribute
            && a.ConstructorArguments.Length == 2
            && a.ConstructorArguments[1].Value is true);
}
