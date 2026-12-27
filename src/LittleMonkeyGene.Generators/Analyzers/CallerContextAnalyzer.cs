using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace LittleMonkeyGene.Generators.Analyzers;

/// <summary>
/// Reports caller context classes that would be skipped, never run, or feed unrelated classes.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CallerContextAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
    [
        DiagnosticDescriptors.CallerContextCannotBeRegistered,
        DiagnosticDescriptors.CallerContextForPrincipal,
        DiagnosticDescriptors.CallerContextForPrimitive,
        DiagnosticDescriptors.HookTakesDbContext,
        DiagnosticDescriptors.HookTakesServiceProvider,
        DiagnosticDescriptors.TakesHttpContextAccessor,
    ];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();

        // A caller context class in a generated-code file is checked as any other, as HookClassAnalyzer explains.
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.RegisterSymbolAction(AnalyzeType, SymbolKind.NamedType);
    }

    private static void AnalyzeType(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (type.TypeKind is not (TypeKind.Class or TypeKind.Struct))
        {
            return;
        }

        var values = type.CallerContextValues().ToList();
        if (values.Count == 0)
        {
            return;
        }

        var location = type.Locations[0];

        // An abstract or generic class is a base of caller context classes, possibly in another project; its concrete
        // subclasses are registered and checked.
        var reason = type.IsOnlyABaseClass()
            ? null
            : Wiring.Faults(type).Select(static f => Reason(f)).FirstOrDefault(static r => r is not null);
        if (reason is not null)
        {
            context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.CallerContextCannotBeRegistered, location, type.Name, reason));
        }

        foreach (var value in values.Where(v => !BoundByBaseInSource(type, v)))
        {
            if (value.DerivesFrom(KnownNames.ClaimsPrincipal))
            {
                context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.CallerContextForPrincipal, location, type.Name, value.Name));
            }
            else if (IsPrimitive(value))
            {
                context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.CallerContextForPrimitive, location, type.Name, value.Name));
            }
        }

        // A class that is also a hook or an operation has its constructor checked by the hook analyzer.
        if (!type.HookInterfaces().Any() && !type.OperationInterfaces().Any())
        {
            HookClassAnalyzer.AnalyzeConstructors(context, type, location, ConstructorOwner.CallerContext);
        }
    }

    /// <summary>
    /// Tells whether a base class declared in this compilation already binds a value type, so that LMG015 and LMG016
    /// are reported there, once, and not again at every subclass. A base class from a referenced assembly is not
    /// analyzed here, so its subclass reports it. The base is read as declared, so that a generic base that a subclass
    /// closes (<c>ValueContext&lt;T&gt;</c> for <c>int</c>) leaves the report to that subclass.
    /// </summary>
    private static bool BoundByBaseInSource(INamedTypeSymbol type, ITypeSymbol value)
        => type.BaseClasses().Any(b => b.Locations.Any(static l => l.IsInSource)
            && b.OriginalDefinition.CallerContextValues().Contains(value, SymbolEqualityComparer.Default));

    /// <summary>
    /// Words a structural fault for LMG013, or returns <see langword="null"/> for one the rule does not name.
    /// </summary>
    private static string? Reason(WiringFault fault)
        => fault switch
        {
            WiringFault.Struct => "a struct",
            WiringFault.NotNameable => "not nameable by generated code (private, protected or file-local)",
            _ => null,
        };

    private static bool IsPrimitive(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
        {
            type = nullable.TypeArguments[0];
        }

        if (type.TypeKind == TypeKind.Enum)
        {
            return true;
        }

        switch (type.SpecialType)
        {
            case SpecialType.System_Object:
            case SpecialType.System_Boolean:
            case SpecialType.System_Char:
            case SpecialType.System_SByte:
            case SpecialType.System_Byte:
            case SpecialType.System_Int16:
            case SpecialType.System_UInt16:
            case SpecialType.System_Int32:
            case SpecialType.System_UInt32:
            case SpecialType.System_Int64:
            case SpecialType.System_UInt64:
            case SpecialType.System_Single:
            case SpecialType.System_Double:
            case SpecialType.System_Decimal:
            case SpecialType.System_String:
            case SpecialType.System_DateTime:
                return true;
        }

        return type.ToDisplayString() is "System.Guid" or "System.DateTimeOffset" or "System.TimeSpan" or "System.Type" or "System.Uri";
    }
}
