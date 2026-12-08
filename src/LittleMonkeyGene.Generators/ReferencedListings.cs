using Microsoft.CodeAnalysis;

namespace LittleMonkeyGene.Generators;

/// <summary>
/// Reads the <c>LittleMonkeyGeneHooks</c> attributes of the assemblies a compilation references, for the generator,
/// which registers the listed classes, and for <c>CallerChainAnalyzer</c>, which checks chains against the listed
/// required caller context classes. Both read the same assemblies, so they agree on what is wired.
/// </summary>
internal static class ReferencedListings
{
    /// <summary>
    /// Lists the classes every referenced assembly built against the core library lists in its
    /// <c>LittleMonkeyGeneHooks</c> attribute, with the assembly that lists them, in the order they are listed.
    /// </summary>
    internal static IEnumerable<(IAssemblySymbol Assembly, INamedTypeSymbol Type)> Read(Compilation compilation, CancellationToken cancellationToken)
    {
        foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Only an assembly built against the core library can carry the attribute; the framework's are skipped.
            if (!assembly.Modules.Any(static m => m.ReferencedAssemblies.Any(static r => r.Name == KnownNames.CoreAssembly)))
            {
                continue;
            }

            foreach (var attribute in assembly.GetAttributes())
            {
                if (attribute.AttributeClass is not { Name: KnownNames.HooksAttribute } attributeClass
                    || attributeClass.ContainingNamespace.ToDisplayString() != KnownNames.Namespace
                    || attribute.ConstructorArguments.Length != 1
                    || attribute.ConstructorArguments[0].Kind != TypedConstantKind.Array)
                {
                    continue;
                }

                foreach (var listed in attribute.ConstructorArguments[0].Values)
                {
                    if (listed.Value is INamedTypeSymbol type)
                    {
                        yield return (assembly, type);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Tells whether a listed type resolves and is still a hook or caller context class the context's project can
    /// register; a listing that is not is stale (LMG035).
    /// </summary>
    internal static bool IsRegistrable(INamedTypeSymbol type)
        => type.TypeKind != TypeKind.Error && type.IsListableFromOtherProject();
}
