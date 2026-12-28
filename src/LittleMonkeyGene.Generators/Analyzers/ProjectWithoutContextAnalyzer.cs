using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace LittleMonkeyGene.Generators.Analyzers;

/// <summary>
/// Reports the hook and caller context classes of a project that declares no context that the context's project cannot
/// register: the generator lists the others in the project's <c>LittleMonkeyGeneHooks</c> attribute.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ProjectWithoutContextAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
    [
        DiagnosticDescriptors.HookNotVisibleToContext,
        DiagnosticDescriptors.CallerContextValueNotVisibleToContext,
    ];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();

        // A marked context or a class in a generated-code file counts as any other, as HookClassAnalyzer explains.
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.RegisterCompilationStartAction(static start =>
        {
            var registrable = new ConcurrentBag<INamedTypeSymbol>();
            var hasMarkedContext = false;
            start.RegisterSymbolAction(
                symbol =>
                {
                    var type = (INamedTypeSymbol)symbol.Symbol;

                    // Any declaration, broken or not, as the generator's hooks listing counts them. A record API class
                    // counts too: it is a declaration LMG042 refuses, and a second warning on every internal hook would
                    // only add noise.
                    if (ContextDeclarations.IsDeclaration(type))
                    {
                        Volatile.Write(ref hasMarkedContext, true);
                    }

                    if (type.IsRegistrableHook() || type.IsRegistrableCallerContext())
                    {
                        registrable.Add(type);
                    }
                },
                SymbolKind.NamedType);

            // The project with the marked context registers its own classes; the rules apply to other projects only.
            // The classes reported here are those IsListableFromOtherProject refuses, which the generator does not list.
            start.RegisterCompilationEndAction(end =>
            {
                if (Volatile.Read(ref hasMarkedContext))
                {
                    return;
                }

                foreach (var type in registrable)
                {
                    if (!type.IsVisibleToOtherProjects())
                    {
                        end.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.HookNotVisibleToContext, type.Locations[0], type.Name));
                        continue;
                    }

                    foreach (var value in type.CallerContextValues().Where(static v => !v.IsPublicEverywhere()).Distinct<ITypeSymbol>(SymbolEqualityComparer.Default))
                    {
                        end.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.CallerContextValueNotVisibleToContext, type.Locations[0], type.Name, value.Name));
                    }
                }
            });
        });
    }
}
