using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LittleMonkeyGene.Generators;

/// <summary>
/// Emits, for every database context marked with <c>[ApiContext]</c>, the code that registers the project's hook
/// classes and fills the hook table. The emitted code names every type directly, so nothing is discovered at run time.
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
            static (attributed, _) => ReadContext((INamedTypeSymbol)attributed.TargetSymbol))
            .Where(static marked => marked is not null)
            .Select(static (marked, _) => marked!);

        // Hooks are found by the interfaces they implement, so every class or record with a base list is inspected.
        var hooks = context.SyntaxProvider.CreateSyntaxProvider(
            static (node, _) => node is ClassDeclarationSyntax { BaseList: not null } or RecordDeclarationSyntax { BaseList: not null },
            static (syntax, cancellationToken) =>
                syntax.SemanticModel.GetDeclaredSymbol(syntax.Node, cancellationToken) is INamedTypeSymbol type
                    ? ReadHook(type)
                    : null)
            .Where(static hook => hook is not null)
            .Select(static (hook, _) => hook!)
            .Collect()
            .Select(static (all, _) => new EquatableArray<HookModel>(
                all.Distinct().OrderBy(static h => h.Type, StringComparer.Ordinal).ToImmutableArray()));

        var callerContexts = context.SyntaxProvider.CreateSyntaxProvider(
            static (node, _) => node is ClassDeclarationSyntax { BaseList: not null } or RecordDeclarationSyntax { BaseList: not null },
            static (syntax, cancellationToken) =>
                syntax.SemanticModel.GetDeclaredSymbol(syntax.Node, cancellationToken) is INamedTypeSymbol type
                    ? ReadCallerContext(type)
                    : null)
            .Where(static caller => caller is not null)
            .Select(static (caller, _) => caller!)
            .Collect()
            .Select(static (all, _) => new EquatableArray<CallerContextModel>(
                all.Distinct().OrderBy(static c => c.Type, StringComparer.Ordinal).ToImmutableArray()));

        context.RegisterSourceOutput(
            contexts.Combine(hooks).Combine(callerContexts),
            static (output, input) => output.AddSource(
                $"{(input.Left.Left.Namespace is null ? string.Empty : input.Left.Left.Namespace + ".")}{input.Left.Left.Name}Api.g.cs",
                Emitter.Emit(input.Left.Left, input.Left.Right, input.Right)));
    }

    private static ContextModel? ReadContext(INamedTypeSymbol context)
    {
        // Generated code cannot name an open generic context; the analyzer reports it.
        if (context.IsOpenGeneric())
        {
            return null;
        }

        var sets = context.EntitySets().ToList();
        var entityTypes = new HashSet<ITypeSymbol>(sets.Select(s => (ITypeSymbol)s.Entity), SymbolEqualityComparer.Default);
        var entities = sets
            .GroupBy(s => s.Entity, SymbolEqualityComparer.Default)
            .Select(g => g.First())
            .Select(s => new EntityModel(
                s.SetName,
                s.Entity.FullName(),
                new EquatableArray<string>(BaseTypes(s.Entity).ToImmutableArray()),
                new EquatableArray<NavigationModel>(Navigations(s.Entity, entityTypes).ToImmutableArray())))
            .OrderBy(e => e.SetName, StringComparer.Ordinal)
            .ToImmutableArray();
        return new ContextModel(
            context.ContainingNamespace.IsGlobalNamespace ? null : context.ContainingNamespace.ToDisplayString(),
            context.Name,
            context.FullName(),
            context.DeclaredAccessibility == Accessibility.Public,
            new EquatableArray<EntityModel>(entities));
    }

    private static IEnumerable<string> BaseClasses(ITypeSymbol type)
    {
        for (var current = type.BaseType; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
        {
            yield return current.FullName();
        }
    }

    private static IEnumerable<string> BaseTypes(INamedTypeSymbol entity)
    {
        for (var current = entity.BaseType; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
        {
            yield return current.FullName();
        }

        foreach (var implemented in entity.AllInterfaces)
        {
            yield return implemented.FullName();
        }
    }

    private static IEnumerable<NavigationModel> Navigations(INamedTypeSymbol entity, HashSet<ITypeSymbol> entityTypes)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var found = new List<NavigationModel>();
        for (INamedTypeSymbol? current = entity; current is not null; current = current.BaseType)
        {
            foreach (var member in current.GetMembers())
            {
                if (member is not IPropertySymbol { IsStatic: false, IsIndexer: false, DeclaredAccessibility: Accessibility.Public } property
                    || property.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == KnownNames.NotMappedAttribute)
                    || !seen.Add(property.Name))
                {
                    continue;
                }

                if (entityTypes.Contains(property.Type.WithNullableAnnotation(NullableAnnotation.None)))
                {
                    found.Add(new NavigationModel(property.Name, property.Type.WithNullableAnnotation(NullableAnnotation.None).FullName(), IsCollection: false));
                }
                else if (ElementType(property.Type) is { } element && entityTypes.Contains(element))
                {
                    found.Add(new NavigationModel(property.Name, element.FullName(), IsCollection: true));
                }
            }
        }

        return found.OrderBy(n => n.Name, StringComparer.Ordinal);
    }

    private static ITypeSymbol? ElementType(ITypeSymbol type)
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

    private static CallerContextModel? ReadCallerContext(INamedTypeSymbol type)
    {
        if (type.TypeKind != TypeKind.Class || type.IsAbstract || type.IsStatic || type.IsOpenGeneric() || !type.IsAccessibleFromAssembly())
        {
            return null;
        }

        var found = type.CallerContextValues()
            .Select(v => (Name: v.FullName(), IsPublic: v.IsPublicEverywhere()))
            .Distinct()
            .OrderBy(v => v.Name, StringComparer.Ordinal)
            .ToImmutableArray();
        if (found.IsEmpty)
        {
            return null;
        }

        var values = found.Select(v => v.Name).ToImmutableArray();
        var nonPublic = found.Where(v => !v.IsPublic).Select(v => v.Name).ToImmutableArray();

        var optional = type.GetAttributes().Any(static a =>
            a.AttributeClass is { Name: KnownNames.OptionalCallerContextAttribute } attributeClass
            && attributeClass.ContainingNamespace.ToDisplayString() == KnownNames.Namespace);
        return new CallerContextModel(type.FullName(), new EquatableArray<string>(values), new EquatableArray<string>(nonPublic), optional);
    }

    private static HookModel? ReadHook(INamedTypeSymbol type)
    {
        if (type.TypeKind != TypeKind.Class || type.IsAbstract || type.IsStatic || type.IsOpenGeneric() || !type.IsAccessibleFromAssembly())
        {
            return null;
        }

        var implementations = type.HookInterfaces()
            .Select(h => new HookImplementation(h.Kind, h.Argument.FullName(), new EquatableArray<string>(BaseClasses(h.Argument).ToImmutableArray())))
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
