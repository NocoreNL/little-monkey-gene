using System.Collections.Immutable;
using LittleMonkeyGene.Generators;
using LittleMonkeyGene.Generators.Tables;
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

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var hasPackage = context.CompilationProvider
            .Select(static (compilation, _) => compilation.GetTypeByMetadataName(ODataEntitySetMetadataName) is not null);

        var contexts = context.SyntaxProvider.ForAttributeWithMetadataName(
            KnownNames.ApiContextAttribute,
            static (node, _) => node is ClassDeclarationSyntax,
            static (attributed, _) => EntityTableReader.Read((INamedTypeSymbol)attributed.TargetSymbol, attributed.SemanticModel.Compilation))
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
                    $"{(model.Namespace is null ? string.Empty : model.Namespace + ".")}{model.ContextName}OData.g.cs",
                    ODataEmitter.Emit(model, input.Left.Right));
            });
    }
}
