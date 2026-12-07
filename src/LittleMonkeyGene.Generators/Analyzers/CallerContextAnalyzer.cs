using System.Collections.Concurrent;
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
        DiagnosticDescriptors.CallerContextNotRegistered,
    ];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterCompilationStartAction(static start =>
        {
            var registrable = new ConcurrentBag<INamedTypeSymbol>();
            var hasMarkedContext = false;
            start.RegisterSymbolAction(
                symbol =>
                {
                    var type = (INamedTypeSymbol)symbol.Symbol;
                    if (!type.IsOpenGeneric()
                        && type.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() == KnownNames.ApiContextAttribute))
                    {
                        Volatile.Write(ref hasMarkedContext, true);
                    }

                    AnalyzeType(symbol, registrable);
                },
                SymbolKind.NamedType);

            // Generated wiring exists only for a marked context of this project; without one nothing registers the class.
            start.RegisterCompilationEndAction(end =>
            {
                if (Volatile.Read(ref hasMarkedContext))
                {
                    return;
                }

                foreach (var type in registrable)
                {
                    end.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.CallerContextNotRegistered, type.Locations[0], type.Name));
                }
            });
        });
    }

    private static void AnalyzeType(SymbolAnalysisContext context, ConcurrentBag<INamedTypeSymbol> registrable)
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
        string? reason = null;
        if (type.TypeKind == TypeKind.Struct)
        {
            reason = "a struct";
        }
        else if (type.IsAbstract)
        {
            reason = "abstract";
        }
        else if (type.IsOpenGeneric())
        {
            reason = "generic";
        }
        else if (!type.IsAccessibleFromAssembly())
        {
            reason = "not nameable by generated code (private, protected or file-local)";
        }

        if (reason is not null)
        {
            context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.CallerContextCannotBeRegistered, location, type.Name, reason));
        }
        else
        {
            registrable.Add(type);
        }

        foreach (var value in values)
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
