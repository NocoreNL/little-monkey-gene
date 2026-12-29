using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace LittleMonkeyGene.Generators.Analyzers;

/// <summary>
/// Reports an operation, built in one expression from <c>IApi.For</c>, that lacks a value a required caller context class needs.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CallerChainAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = [DiagnosticDescriptors.ChainWithoutRequiredValue];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterCompilationStartAction(static start =>
        {
            var required = new Lazy<ImmutableArray<(INamedTypeSymbol Type, EquatableArray<string> Contexts)>>(() => FindRequired(start.Compilation, start.CancellationToken));
            start.RegisterOperationAction(operation => AnalyzeInvocation(operation, required), OperationKind.Invocation);
        });
    }

    /// <summary>
    /// Finds the required caller context classes the context's project registers: its own, and those referenced
    /// assemblies list, from the same <see cref="ReferencedClasses"/> the generator wires. A class reached twice, as through a linked file or two
    /// listings, counts once, as the local class. Each comes with the contexts it is limited to, read as the generator
    /// reads them (<see cref="ModelReader.Contexts"/>), so that a chain is checked against its own context's classes only.
    /// </summary>
    private static ImmutableArray<(INamedTypeSymbol Type, EquatableArray<string> Contexts)> FindRequired(Compilation compilation, CancellationToken cancellationToken)
    {
        var found = SourceTypes.All(compilation)
            .Where(IsRequired)
            .Select(static t => (Type: t, Contexts: ModelReader.Contexts(t)))
            .ToList();
        foreach (var listed in ReferencedClasses.For(compilation, cancellationToken).Merged.Where(static l => l.IsRegistrable && IsRequired(l.Type)))
        {
            if (listed.ReadCallerContext() is { } model)
            {
                found.Add((listed.Type, model.Contexts));
            }
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        return found
            .Where(r => seen.Add(r.Type.ToDisplayString()))
            .OrderBy(static r => r.Type.ToDisplayString(), StringComparer.Ordinal)
            .ToImmutableArray();
    }

    private static bool IsRequired(INamedTypeSymbol type)
        => type.IsRegistrableCallerContext() && !type.IsOptionalCallerContext();

    private static INamedTypeSymbol? FindApi(INamedTypeSymbol type)
        => CoreTypes.IsCore(type, KnownNames.ApiInterface) ? type : type.AllInterfaces.FirstOrDefault(static i => CoreTypes.IsCore(i, KnownNames.ApiInterface));

    // The method names below are matched in code rather than held in static sets, so that mutation testing, which
    // reuses a test host across mutants, sees a changed name.
    private static bool IsQueryMember(string name)
        => name is "Where" or "Select" or "SelectMany" or "OrderBy" or "OrderByDescending" or "ThenBy" or "ThenByDescending" or "Skip" or "Take" or "WithConcurrencyTokens";

    private static bool IsQueryTerminal(string name)
        => name is "ToListAsync" or "FirstOrDefaultAsync" or "CountAsync" or "AnyAsync";

    private static bool IsVersionedQueryTerminal(string name)
        => name is "ToListAsync" or "FirstOrDefaultAsync";

    private static bool IsCallerTerminal(string name)
        => name is "InsertAsync" or "UpdateAsync" or "ReplaceAsync" or "DeleteAsync";

    private static bool IsTerminal(IMethodSymbol method)
        => (IsQueryTerminal(method.Name) && CoreTypes.IsCore(method.ContainingType, KnownNames.ApiQuery))
            || (IsVersionedQueryTerminal(method.Name) && CoreTypes.IsCore(method.ContainingType, KnownNames.VersionedQuery))
            || (IsCallerTerminal(method.Name) && CoreTypes.IsCore(method.ContainingType, KnownNames.ApiCaller))
            || (IsGeneratedOperation(method)
                && method.ReturnType is INamedTypeSymbol { Name: "Task", TypeArguments.Length: 1 } task
                && task.ContainingNamespace.ToDisplayString() == KnownNames.TasksNamespace
                && CoreTypes.IsCore(task.TypeArguments[0], KnownNames.ApiResult));

    /// <summary>
    /// Tells whether a method is a typed in-process method the generator wrote for an operation: an extension of
    /// <c>ApiCaller</c> in a generated <c>{Context}Api</c> class.
    /// </summary>
    private static bool IsGeneratedOperation(IMethodSymbol method)
        => method.IsExtensionMethod
            && method.Parameters.Length > 0
            && CoreTypes.IsCore(method.Parameters[0].Type, KnownNames.ApiCaller)
            && method.ContainingType is { IsStatic: true } container
            && container.Name.EndsWith("Api", StringComparison.Ordinal)
            && container.GetAttributes().Any(static a =>
                a.AttributeClass?.ToDisplayString() == KnownNames.GeneratedCodeAttribute
                && a.ConstructorArguments.Length > 0
                && a.ConstructorArguments[0].Value is SourceText.GeneratorName);

    private static void AnalyzeInvocation(OperationAnalysisContext context, Lazy<ImmutableArray<(INamedTypeSymbol Type, EquatableArray<string> Contexts)>> required)
    {
        var terminal = (IInvocationOperation)context.Operation;
        if (!IsTerminal(terminal.TargetMethod))
        {
            return;
        }

        var passed = new List<ITypeSymbol>();
        INamedTypeSymbol? reached = null;
        var current = OperationChain.Receiver(terminal);
        while (current is not null)
        {
            current = OperationChain.Strip(current, throughAwait: false);
            if (current is not IInvocationOperation link)
            {
                break;
            }

            var method = link.TargetMethod;
            if (method.Name == "For" && method.Parameters.Length > 0
                && method.Parameters.Last().Type.ToDisplayString() == KnownNames.ClaimsPrincipal
                && FindApi(method.ContainingType) is { } api)
            {
                // Only a context this compilation generates code for has its caller context classes known here; it
                // may live in another assembly when an API class declares it.
                // A conditional access (api?.For(user)...) may skip the whole operation; stay silent.
                if (OperationChain.Receiver(link) is { } source
                    && OperationChain.Strip(source, throughAwait: false) is not IConditionalAccessInstanceOperation
                    && api.TypeArguments[0] is INamedTypeSymbol marked
                    && ContextDeclarations.Generated(context.Compilation).Any(d => SymbolEqualityComparer.Default.Equals(d.Context, marked)))
                {
                    reached = marked;
                }

                break;
            }

            if (method.Name == "For" && method.IsExtensionMethod && method.Parameters.Length == 2 && CoreTypes.IsCore(method.Parameters[0].Type, KnownNames.ApiCaller))
            {
                passed.Add(method.Parameters.Last().Type.WithoutTupleNames());
            }
            else if (method.Name == "With" && CoreTypes.IsCore(method.ContainingType, KnownNames.ApiCaller) && method.TypeArguments.Length == 1)
            {
                passed.Add(method.TypeArguments[0].WithoutTupleNames());
            }
            else if (!(method.Name == "Query" && CoreTypes.IsCore(method.ContainingType, KnownNames.ApiCaller))
                && !(IsQueryMember(method.Name) && CoreTypes.IsCore(method.ContainingType, KnownNames.ApiQuery))
                && !(IsGeneratedOperation(method) && CoreTypes.IsCore(method.ReturnType, KnownNames.ApiQuery)))
            {
                return;
            }

            current = OperationChain.Receiver(link);
        }

        if (reached is null)
        {
            return;
        }

        // Only the required classes that apply to the chain's context are asked for their values.
        var chainContext = reached.FullName();
        foreach (var (type, contexts) in required.Value)
        {
            if (!ContextLimits.Applies(contexts, chainContext))
            {
                continue;
            }

            var values = type.CallerContextValues().ToList();
            var satisfied = values.Any(v => v.ToDisplayString() == KnownNames.ClaimsPrincipal)
                || values.Any(v => passed.Any(p => SymbolEqualityComparer.Default.Equals(p, v)));
            if (!satisfied)
            {
                context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.ChainWithoutRequiredValue, terminal.Syntax.GetLocation(), type.Name));
            }
        }
    }
}
