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

        // Hooks and caller context classes are found by the interfaces they implement, so every class or record with a
        // base list is inspected once, for both.
        var classes = context.SyntaxProvider.CreateSyntaxProvider(
            static (node, _) => node is ClassDeclarationSyntax { BaseList: not null } or RecordDeclarationSyntax { BaseList: not null },
            static (syntax, cancellationToken) =>
                syntax.SemanticModel.GetDeclaredSymbol(syntax.Node, cancellationToken) is INamedTypeSymbol type
                    ? new ClassModels(ReadHook(type), ModelReader.ReadCallerContext(type))
                    : null)
            .Where(static models => models is { Hook: not null } or { CallerContext: not null })
            .Select(static (models, _) => models!)
            .Collect();

        var hooks = classes.Select(static (all, _) => new EquatableArray<HookModel>(
            all.Select(static m => m.Hook).OfType<HookModel>().Distinct().OrderBy(static h => h.Type, StringComparer.Ordinal).ToImmutableArray()));
        var callerContexts = classes.Select(static (all, _) => new EquatableArray<CallerContextModel>(
            all.Select(static m => m.CallerContext).OfType<CallerContextModel>().Distinct().OrderBy(static c => c.Type, StringComparer.Ordinal).ToImmutableArray()));

        context.RegisterSourceOutput(
            contexts.Combine(hooks).Combine(callerContexts),
            static (output, input) => output.AddSource(
                $"{(input.Left.Left.Namespace is null ? string.Empty : input.Left.Left.Namespace + ".")}{input.Left.Left.Name}Api.g.cs",
                Emitter.Emit(input.Left.Left, input.Left.Right, input.Right)));
    }

    private static ContextModel? ReadContext(INamedTypeSymbol context)
    {
        // Generated code cannot name an open generic context (LMG011), nor one that is private, protected or
        // file-local, itself or a type it is nested in (LMG019); the analyzer reports both.
        if (context.IsOpenGeneric() || !context.IsAccessibleFromAssembly())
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
        return new ContextModel(
            context.ContainingNamespace.IsGlobalNamespace ? null : context.ContainingNamespace.ToDisplayString(),
            context.GeneratedBaseName(),
            context.FullName(),
            context.IsPublicEverywhere(),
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
