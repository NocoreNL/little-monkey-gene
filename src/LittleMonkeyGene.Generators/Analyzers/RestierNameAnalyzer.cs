using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace LittleMonkeyGene.Generators.Analyzers;

/// <summary>
/// Points out methods that follow RESTier's naming conventions. RESTier found such methods by reflection; here
/// they are never called, so the developer is pointed to the hook interfaces.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class RestierNameAnalyzer : DiagnosticAnalyzer
{
    private static readonly Regex Convention = new(
        "^(OnFilter|CanInsert|CanUpdate|CanDelete|OnInserting|OnInserted|OnUpdating|OnUpdated|OnDeleting|OnDeleted)[A-Z]",
        RegexOptions.CultureInvariant);

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        [DiagnosticDescriptors.RestierStyleName];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterSymbolAction(AnalyzeMethod, SymbolKind.Method);
    }

    private static void AnalyzeMethod(SymbolAnalysisContext context)
    {
        var method = (IMethodSymbol)context.Symbol;
        if (method.MethodKind == MethodKind.Ordinary
            && Convention.IsMatch(method.Name)
            && method.ContainingType.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == KnownNames.ApiContextAttribute))
        {
            context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.RestierStyleName, method.Locations[0], method.Name));
        }
    }
}
