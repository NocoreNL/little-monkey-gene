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
    private static readonly ImmutableHashSet<string> QueryMembers = ImmutableHashSet.Create(
        "Where", "Select", "SelectMany", "OrderBy", "OrderByDescending", "ThenBy", "ThenByDescending", "Skip", "Take", "WithConcurrencyTokens");

    private static readonly ImmutableHashSet<string> QueryTerminals = ImmutableHashSet.Create(
        "ToListAsync", "FirstOrDefaultAsync", "CountAsync", "AnyAsync");

    private static readonly ImmutableHashSet<string> VersionedQueryTerminals = ImmutableHashSet.Create(
        "ToListAsync", "FirstOrDefaultAsync");

    private static readonly ImmutableHashSet<string> CallerTerminals = ImmutableHashSet.Create(
        "InsertAsync", "UpdateAsync", "ReplaceAsync", "DeleteAsync");

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = [DiagnosticDescriptors.ChainWithoutRequiredValue];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterCompilationStartAction(static start =>
        {
            var required = new Lazy<ImmutableArray<INamedTypeSymbol>>(() => FindRequired(start.Compilation, start.CancellationToken));
            start.RegisterOperationAction(operation => AnalyzeInvocation(operation, required), OperationKind.Invocation);
        });
    }

    /// <summary>
    /// Finds the required caller context classes the context's project registers: its own, and those referenced
    /// assemblies list, read as the generator reads them. A class reached twice, as through a linked file or two
    /// listings, counts once, as the local class.
    /// </summary>
    private static ImmutableArray<INamedTypeSymbol> FindRequired(Compilation compilation, CancellationToken cancellationToken)
    {
        var found = new List<INamedTypeSymbol>();
        var pending = new Stack<INamespaceOrTypeSymbol>();
        pending.Push(compilation.Assembly.GlobalNamespace);
        while (pending.Count > 0)
        {
            foreach (var member in pending.Pop().GetMembers())
            {
                if (member is INamespaceOrTypeSymbol container)
                {
                    pending.Push(container);
                }

                if (member is INamedTypeSymbol type && IsRequired(type))
                {
                    found.Add(type);
                }
            }
        }

        found.AddRange(ReferencedListings.Read(compilation, cancellationToken)
            .Select(static listed => listed.Type)
            .Where(static type => ReferencedListings.IsRegistrable(type) && IsRequired(type)));

        var seen = new HashSet<string>(StringComparer.Ordinal);
        return found
            .Where(t => seen.Add(t.ToDisplayString()))
            .OrderBy(static t => t.ToDisplayString(), StringComparer.Ordinal)
            .ToImmutableArray();
    }

    private static bool IsRequired(INamedTypeSymbol type)
        => type.IsRegistrableCallerContext() && !type.IsOptionalCallerContext();

    private static INamedTypeSymbol? FindApi(INamedTypeSymbol type)
        => CoreTypes.IsCore(type, KnownNames.ApiInterface) ? type : type.AllInterfaces.FirstOrDefault(static i => CoreTypes.IsCore(i, KnownNames.ApiInterface));

    private static bool IsTerminal(IMethodSymbol method)
        => (QueryTerminals.Contains(method.Name) && CoreTypes.IsCore(method.ContainingType, KnownNames.ApiQuery))
            || (VersionedQueryTerminals.Contains(method.Name) && CoreTypes.IsCore(method.ContainingType, KnownNames.VersionedQuery))
            || (CallerTerminals.Contains(method.Name) && CoreTypes.IsCore(method.ContainingType, KnownNames.ApiCaller))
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

    private static void AnalyzeInvocation(OperationAnalysisContext context, Lazy<ImmutableArray<INamedTypeSymbol>> required)
    {
        var terminal = (IInvocationOperation)context.Operation;
        if (!IsTerminal(terminal.TargetMethod))
        {
            return;
        }

        var passed = new List<ITypeSymbol>();
        var reachedApi = false;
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
                // Only a marked context of this compilation has its caller context classes known here.
                // A conditional access (api?.For(user)...) may skip the whole operation; stay silent.
                reachedApi = OperationChain.Receiver(link) is { } source
                    && OperationChain.Strip(source, throughAwait: false) is not IConditionalAccessInstanceOperation
                    && api.TypeArguments[0] is INamedTypeSymbol marked
                    && SymbolEqualityComparer.Default.Equals(marked.ContainingAssembly, context.Compilation.Assembly)
                    && CoreTypes.IsApiContext(marked);
                break;
            }

            if (method.Name == "For" && method.IsExtensionMethod && method.Parameters.Length == 2 && CoreTypes.IsCore(method.Parameters[0].Type, KnownNames.ApiCaller))
            {
                passed.Add(method.Parameters.Last().Type);
            }
            else if (method.Name == "With" && CoreTypes.IsCore(method.ContainingType, KnownNames.ApiCaller) && method.TypeArguments.Length == 1)
            {
                passed.Add(method.TypeArguments[0]);
            }
            else if (!(method.Name == "Query" && CoreTypes.IsCore(method.ContainingType, KnownNames.ApiCaller))
                && !(QueryMembers.Contains(method.Name) && CoreTypes.IsCore(method.ContainingType, KnownNames.ApiQuery))
                && !(IsGeneratedOperation(method) && CoreTypes.IsCore(method.ReturnType, KnownNames.ApiQuery)))
            {
                return;
            }

            current = OperationChain.Receiver(link);
        }

        if (!reachedApi)
        {
            return;
        }

        foreach (var type in required.Value)
        {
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
