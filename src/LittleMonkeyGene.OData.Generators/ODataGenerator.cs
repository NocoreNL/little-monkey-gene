using System.Collections.Immutable;
using LittleMonkeyGene.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LittleMonkeyGene.OData.Generators;

/// <summary>
/// Emits, for every database context marked with <c>[ApiContext]</c>, the OData descriptor table: one closed generic
/// descriptor per entity set, property and navigation, built from compiler-written lambdas, so the OData adapter needs
/// no reflection. Also emits a typed <c>Add</c> per caller context value type. Emits nothing unless the compilation
/// references the OData package.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class ODataGenerator : IIncrementalGenerator
{
    private const string ODataEntitySetMetadataName = "LittleMonkeyGene.ODataEntitySet`1";
    private const string SetsRequiredMembersAttribute = "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute";
    private const string ObsoleteAttribute = "System.ObsoleteAttribute";

    private static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var hasPackage = context.CompilationProvider
            .Select(static (compilation, _) => compilation.GetTypeByMetadataName(ODataEntitySetMetadataName) is not null);

        var contexts = context.SyntaxProvider.ForAttributeWithMetadataName(
            KnownNames.ApiContextAttribute,
            static (node, _) => node is ClassDeclarationSyntax,
            static (attributed, _) => ReadContext((INamedTypeSymbol)attributed.TargetSymbol, attributed.SemanticModel.Compilation))
            .Where(static marked => marked is not null)
            .Select(static (marked, _) => marked!);

        // Caller context classes are found the way the Core generator finds them, so both agree on the value types.
        var callerContexts = context.SyntaxProvider.CreateSyntaxProvider(
            static (node, _) => node is ClassDeclarationSyntax { BaseList: not null } or RecordDeclarationSyntax { BaseList: not null },
            static (syntax, cancellationToken) =>
                syntax.SemanticModel.GetDeclaredSymbol(syntax.Node, cancellationToken) is INamedTypeSymbol type
                    ? ModelReader.ReadCallerContext(type)
                    : null)
            .Where(static caller => caller is not null)
            .Select(static (caller, _) => caller!)
            .Collect()
            .Select(static (all, _) => new EquatableArray<CallerContextModel>(
                all.Distinct().OrderBy(static c => c.Type, StringComparer.Ordinal).ToImmutableArray()));

        context.RegisterSourceOutput(
            contexts.Combine(callerContexts).Combine(hasPackage),
            static (output, input) =>
            {
                if (!input.Right)
                {
                    return;
                }

                var model = input.Left.Left;
                output.AddSource(
                    $"{(model.Namespace is null ? string.Empty : model.Namespace + ".")}{model.Name}OData.g.cs",
                    ODataEmitter.Emit(model, input.Left.Right));
            });
    }

    private static ODataContextModel? ReadContext(INamedTypeSymbol context, Compilation compilation)
    {
        // Generated code cannot name an open generic context (LMG011), nor one that is private, protected or
        // file-local, itself or a type it is nested in (LMG019); the Core analyzer reports both.
        if (context.IsOpenGeneric() || !context.IsAccessibleFromAssembly())
        {
            return null;
        }

        var entities = ModelReader.ExposedEntities(context, out var entityTypes)
            .Select(s => new ODataEntityModel(
                s.SetName,
                s.Entity.FullName(),
                NotCreatableBecause(s.Entity, compilation),
                new EquatableArray<ODataPropertyModel>(Properties(s.Entity, entityTypes, compilation)),
                new EquatableArray<NavigationModel>(ModelReader.Navigations(s.Entity, entityTypes).ToImmutableArray())))
            .ToImmutableArray();
        return new ODataContextModel(
            context.ContainingNamespace.IsGlobalNamespace ? null : context.ContainingNamespace.ToDisplayString(),
            context.GeneratedBaseName(),
            context.FullName(),
            context.IsPublicEverywhere(),
            new EquatableArray<ODataEntityModel>(entities));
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
    private static ImmutableArray<ODataPropertyModel> Properties(INamedTypeSymbol entity, HashSet<ITypeSymbol> entityTypes, Compilation compilation)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var levels = new List<List<ODataPropertyModel>>();
        for (INamedTypeSymbol? current = entity; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
        {
            var level = new List<ODataPropertyModel>();
            foreach (var member in current.GetMembers())
            {
                // Every name counts as seen, whatever its accessibility: a non-public property that hides a public one
                // would bind instead of it in generated code, so the name is not described at all.
                if (member is IPropertySymbol { IsStatic: false, IsIndexer: false } property
                    && seen.Add(property.Name)
                    && property.DeclaredAccessibility == Accessibility.Public
                    && IsDescribable(property, entityTypes, compilation))
                {
                    level.Add(new ODataPropertyModel(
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
