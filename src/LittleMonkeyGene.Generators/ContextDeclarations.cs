using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LittleMonkeyGene.Generators;

/// <summary>
/// Which context a type declares, in either form: <c>[ApiContext]</c> on the context itself, or
/// <c>[ApiContext&lt;TContext&gt;]</c> on an API class; and the one rule for which declarations get generated code (the
/// drop rule), which the generator's merge and the analyzers share, so that they skip exactly the same declarations.
/// </summary>
internal static class ContextDeclarations
{
    // The simple name of both attribute classes, without arity, as CoreTypes.IsCore compares it.
    private const string AttributeName = "ApiContextAttribute";

    private static readonly ConditionalWeakTable<Compilation, StrongBox<ImmutableArray<(INamedTypeSymbol Declaration, INamedTypeSymbol Context)>>> Cache = new();

    /// <summary>
    /// Returns the context a type declares: the type itself when it carries <c>[ApiContext]</c>; the type argument when
    /// it carries <c>[ApiContext&lt;T&gt;]</c> and the argument resolves to a named type. When a type carries both, the
    /// generic form wins here, and <see cref="Fault"/> refuses it.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <returns>The declared context, or <see langword="null"/> when the type declares none.</returns>
    internal static INamedTypeSymbol? DeclaredContext(INamedTypeSymbol type)
    {
        var (onContext, onApiClass, argument) = Forms(type);
        return onApiClass ? argument : onContext ? type : null;
    }

    /// <summary>
    /// Tells whether a type is a declaration of a context, whatever its faults: a class that is not open generic and
    /// carries <c>[ApiContext&lt;T&gt;]</c>, or carries <c>[ApiContext]</c> and is not a record, as the generator reads
    /// them. This is "the project has a declaration": a broken declaration still makes the project a context project.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <returns>Whether the type declares a context.</returns>
    internal static bool IsDeclaration(INamedTypeSymbol type)
    {
        if (type.TypeKind != TypeKind.Class || type.IsOpenGeneric())
        {
            return false;
        }

        var (onContext, onApiClass, _) = Forms(type);
        return onApiClass || (onContext && !type.IsRecord);
    }

    /// <summary>
    /// Returns the per-declaration part of the drop rule: why a declaration gets no generated code, whatever the other
    /// declarations of the compilation, in the order of <see cref="DeclarationFault"/>.
    /// </summary>
    /// <param name="declaration">The type that carries the attribute: the context, or the API class.</param>
    /// <param name="compilation">The compilation the declaration belongs to.</param>
    /// <returns>The first fault, or <see cref="DeclarationFault.None"/>.</returns>
    internal static DeclarationFault Fault(INamedTypeSymbol declaration, Compilation compilation)
    {
        var (onContext, onApiClass, argument) = Forms(declaration);
        if (onContext && onApiClass)
        {
            return DeclarationFault.BothForms;
        }

        var context = onApiClass ? argument : declaration;
        if (context is null || (onApiClass && !context.DerivesFrom(KnownNames.DbContext)) || !(onContext || onApiClass))
        {
            return DeclarationFault.NoContext;
        }

        if (onApiClass && declaration.IsRecord)
        {
            return DeclarationFault.Record;
        }

        if (onApiClass && declaration.DerivesFrom(KnownNames.DbContext))
        {
            return DeclarationFault.IsDbContext;
        }

        if (declaration.IsOpenGeneric() || context.IsOpenGeneric())
        {
            return DeclarationFault.Generic;
        }

        if (!ModelReader.GetsGeneratedCode(declaration) || !ModelReader.GetsGeneratedCode(context))
        {
            return DeclarationFault.NotNameable;
        }

        if (onApiClass && !SymbolEqualityComparer.Default.Equals(context.ContainingAssembly, compilation.Assembly))
        {
            if (CoreTypes.IsApiContext(context))
            {
                return DeclarationFault.DeclaredInReference;
            }

            if (!context.IsPublicEverywhere())
            {
                return DeclarationFault.ContextNotPublic;
            }

            if (ModelReader.ExposedEntities(context, out _).Any(static e => !e.Entity.IsPublicEverywhere()))
            {
                return DeclarationFault.EntityNotPublic;
            }
        }

        return DeclarationFault.None;
    }

    /// <summary>
    /// Returns the key the declarations of one context share, so that two declarations of it can be told apart from
    /// declarations of two contexts.
    /// </summary>
    /// <param name="context">The context.</param>
    /// <returns>The fully qualified name of the context.</returns>
    internal static string ContextKey(INamedTypeSymbol context) => context.FullName();

    /// <summary>
    /// Returns the fully qualified names of the classes generated for a declaration: <c>{Base}Api</c>,
    /// <c>{Base}OData</c> and <c>{Base}GraphQL</c>, in the declaration's namespace. The generator's merge and
    /// <see cref="Generated"/> compare these same strings.
    /// </summary>
    /// <param name="declaration">The type that carries the attribute.</param>
    /// <param name="context">The context it declares.</param>
    /// <returns>The three names, each starting with <c>global::</c>.</returns>
    internal static ImmutableArray<string> GeneratedNames(INamedTypeSymbol declaration, INamedTypeSymbol context)
    {
        var prefix = "global::" + (declaration.ContainingNamespace.IsGlobalNamespace ? string.Empty : declaration.ContainingNamespace.ToDisplayString() + ".");
        var baseName = context.GeneratedBaseName();
        return [prefix + SourceText.ApiClassName(baseName), prefix + baseName + "OData", prefix + baseName + "GraphQL"];
    }

    /// <summary>
    /// Lists every declaration of the compilation with its context, faults included, once per attribute: a class that
    /// carries both forms is listed twice, as the generator reads it once per form. A record counts only in the
    /// API-class form, and an argument that does not resolve declares nothing.
    /// </summary>
    /// <param name="compilation">The compilation.</param>
    /// <returns>The declarations, in the order of <see cref="SourceTypes.All"/>.</returns>
    internal static ImmutableArray<(INamedTypeSymbol Declaration, INamedTypeSymbol Context)> For(Compilation compilation)
    {
        var found = ImmutableArray.CreateBuilder<(INamedTypeSymbol Declaration, INamedTypeSymbol Context)>();
        foreach (var type in SourceTypes.All(compilation))
        {
            if (type.TypeKind != TypeKind.Class)
            {
                continue;
            }

            var (onContext, onApiClass, argument) = Forms(type);
            if (onContext && !type.IsRecord)
            {
                found.Add((type, type));
            }

            if (onApiClass && argument is not null)
            {
                found.Add((type, argument));
            }
        }

        return found.ToImmutable();
    }

    /// <summary>
    /// Lists the declarations of <see cref="For"/> that get generated code: no <see cref="Fault"/>, the only
    /// declaration of their context, and none of their generated names taken by another such declaration or by a type
    /// of the compilation (<see cref="TakenBy"/>). This is the analyzers' copy of the generator's merge in <c>ApiGenerator</c>; both apply
    /// <see cref="Kept"/>, so the two must change together. Built once per compilation.
    /// </summary>
    /// <param name="compilation">The compilation.</param>
    /// <returns>The declarations that get generated code, with their contexts.</returns>
    internal static ImmutableArray<(INamedTypeSymbol Declaration, INamedTypeSymbol Context)> Generated(Compilation compilation)
        => Cache.GetValue(compilation, static c => new StrongBox<ImmutableArray<(INamedTypeSymbol Declaration, INamedTypeSymbol Context)>>(
            [
                .. Kept(
                    For(c),
                    static d => ContextKey(d.Context),
                    static d => GeneratedNames(d.Declaration, d.Context),
                    d => IsNameTaken(d.Declaration, d.Context, c),
                    d => Fault(d.Declaration, c) == DeclarationFault.None),
            ])).Value!;

    /// <summary>
    /// Applies the drop rule across declarations: keeps a declaration that is the only one of its context and is sound,
    /// unless one of its generated names equals one of another kept declaration's, or is taken by a type of the
    /// compilation (<see cref="TakenBy"/>). The generator's merge applies it to equatable models, <see cref="Generated"/>
    /// to symbols, on the same strings and the same <see cref="IsNameTaken"/>.
    /// </summary>
    /// <typeparam name="T">The representation of a declaration.</typeparam>
    /// <param name="declarations">Every declaration of the compilation, sound or not.</param>
    /// <param name="contextKey">The <see cref="ContextKey"/> of a declaration's context.</param>
    /// <param name="generatedNames">The <see cref="GeneratedNames"/> of a declaration.</param>
    /// <param name="nameTaken">The <see cref="IsNameTaken"/> of a declaration.</param>
    /// <param name="isSound">Whether the declaration has no <see cref="Fault"/>.</param>
    /// <returns>The declarations that get generated code, in their original order.</returns>
    internal static IEnumerable<T> Kept<T>(
        IReadOnlyList<T> declarations,
        Func<T, string> contextKey,
        Func<T, IEnumerable<string>> generatedNames,
        Func<T, bool> nameTaken,
        Func<T, bool> isSound)
    {
        var perContext = declarations.GroupBy(contextKey, StringComparer.Ordinal).ToDictionary(static g => g.Key, static g => g.Count(), StringComparer.Ordinal);
        var single = declarations.Where(d => perContext[contextKey(d)] == 1 && isSound(d)).ToList();
        var perName = single.SelectMany(d => generatedNames(d).Distinct(StringComparer.Ordinal))
            .GroupBy(static n => n, StringComparer.Ordinal)
            .ToDictionary(static g => g.Key, static g => g.Count(), StringComparer.Ordinal);
        return single.Where(d => !nameTaken(d) && generatedNames(d).All(n => perName[n] == 1));
    }

    /// <summary>
    /// Tells whether a type of the compilation takes one of the generated names of a declaration, as
    /// <see cref="TakenBy"/> reads it.
    /// </summary>
    /// <param name="declaration">The type that carries the attribute.</param>
    /// <param name="context">The context it declares.</param>
    /// <param name="compilation">The compilation the declaration belongs to.</param>
    /// <returns>Whether one of the names is taken.</returns>
    internal static bool IsNameTaken(INamedTypeSymbol declaration, INamedTypeSymbol context, Compilation compilation)
        => GeneratedNames(declaration, context).Any(n => TakenBy(n, compilation) is not null);

    /// <summary>
    /// Returns the type of the compilation's own assembly that has a generated name already, so that the class
    /// generated under that name would clash with it (CS0101 or CS0260): any type of that full name, the declaration
    /// itself or another declaration included, except one that only extends the generated class: a type whose every
    /// declaration is <see langword="partial"/> and that declares no context. The generated classes are such types, so
    /// the analyzers, which see them, and the generator, which does not, answer alike.
    /// </summary>
    /// <param name="generatedName">One of the <see cref="GeneratedNames"/>, starting with <c>global::</c>.</param>
    /// <param name="compilation">The compilation.</param>
    /// <returns>The type that takes the name, or <see langword="null"/> when it is free.</returns>
    internal static INamedTypeSymbol? TakenBy(string generatedName, Compilation compilation)
    {
        var type = compilation.Assembly.GetTypeByMetadataName(generatedName.Substring("global::".Length));
        if (type is null)
        {
            return null;
        }

        var extends = DeclaredContext(type) is null
            && type.DeclaringSyntaxReferences.All(static r => r.GetSyntax() is TypeDeclarationSyntax t && t.Modifiers.Any(SyntaxKind.PartialKeyword));
        return extends ? null : type;
    }

    /// <summary>
    /// Reads which forms of the attribute a type carries, matched by the original definition's name and arity in the
    /// core namespace, and the type argument of the generic form when it resolves to a named type.
    /// </summary>
    private static (bool OnContext, bool OnApiClass, INamedTypeSymbol? Argument) Forms(INamedTypeSymbol type)
    {
        var onContext = false;
        var onApiClass = false;
        INamedTypeSymbol? argument = null;
        foreach (var attribute in type.GetAttributes())
        {
            if (!CoreTypes.IsCore(attribute.AttributeClass, AttributeName))
            {
                continue;
            }

            switch (attribute.AttributeClass!.OriginalDefinition.Arity)
            {
                case 0:
                    onContext = true;
                    break;
                case 1:
                    onApiClass = true;
                    argument = attribute.AttributeClass.TypeArguments[0] is INamedTypeSymbol { TypeKind: not TypeKind.Error } named ? named : null;
                    break;
            }
        }

        return (onContext, onApiClass, argument);
    }
}
