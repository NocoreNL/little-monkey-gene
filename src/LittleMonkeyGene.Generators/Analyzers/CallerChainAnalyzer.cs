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

    private static bool IsCore(INamedTypeSymbol? type, string name)
        => type is not null
            && type.OriginalDefinition.Name == name
            && type.ContainingNamespace is { Name: KnownNames.Namespace, ContainingNamespace.IsGlobalNamespace: true };

    private static INamedTypeSymbol? FindApi(INamedTypeSymbol type)
        => IsCore(type, "IApi") ? type : type.AllInterfaces.FirstOrDefault(static i => IsCore(i, "IApi"));

    private static IOperation? Receiver(IInvocationOperation invocation)
        => invocation.Instance ?? (invocation.TargetMethod.IsExtensionMethod && invocation.Arguments.Length > 0 ? invocation.Arguments[0].Value : null);

    private static IOperation Strip(IOperation operation)
    {
        while (true)
        {
            switch (operation)
            {
                case IParenthesizedOperation parenthesized:
                    operation = parenthesized.Operand;
                    break;
                case IConversionOperation conversion:
                    operation = conversion.Operand;
                    break;
                default:
                    return operation;
            }
        }
    }

    private static bool IsTerminal(IMethodSymbol method)
        => (QueryTerminals.Contains(method.Name) && IsCore(method.ContainingType, "ApiQuery"))
            || (VersionedQueryTerminals.Contains(method.Name) && IsCore(method.ContainingType, "VersionedQuery"))
            || (CallerTerminals.Contains(method.Name) && IsCore(method.ContainingType, "ApiCaller"))
            || (IsGeneratedOperation(method)
                && method.ReturnType is INamedTypeSymbol { Name: "Task", TypeArguments.Length: 1 } task
                && task.ContainingNamespace.ToDisplayString() == "System.Threading.Tasks"
                && IsCore(task.TypeArguments[0] as INamedTypeSymbol, "ApiResult"));

    /// <summary>
    /// Tells whether a method is a typed in-process method the generator wrote for an operation: an extension of
    /// <c>ApiCaller</c> in a generated <c>{Context}Api</c> class.
    /// </summary>
    private static bool IsGeneratedOperation(IMethodSymbol method)
        => method.IsExtensionMethod
            && method.Parameters.Length > 0
            && IsCore(method.Parameters[0].Type as INamedTypeSymbol, "ApiCaller")
            && method.ContainingType is { IsStatic: true } container
            && container.Name.EndsWith("Api", StringComparison.Ordinal)
            && container.GetAttributes().Any(static a =>
                a.AttributeClass?.ToDisplayString() == "System.CodeDom.Compiler.GeneratedCodeAttribute"
                && a.ConstructorArguments.Length > 0
                && a.ConstructorArguments[0].Value is "LittleMonkeyGene.Generators");

    private static void AnalyzeInvocation(OperationAnalysisContext context, Lazy<ImmutableArray<INamedTypeSymbol>> required)
    {
        var terminal = (IInvocationOperation)context.Operation;
        if (!IsTerminal(terminal.TargetMethod))
        {
            return;
        }

        var passed = new List<ITypeSymbol>();
        var reachedApi = false;
        var current = Receiver(terminal);
        while (current is not null)
        {
            current = Strip(current);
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
                reachedApi = Receiver(link) is { } source
                    && Strip(source) is not IConditionalAccessInstanceOperation
                    && api.TypeArguments[0] is INamedTypeSymbol marked
                    && SymbolEqualityComparer.Default.Equals(marked.ContainingAssembly, context.Compilation.Assembly)
                    && marked.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() == KnownNames.ApiContextAttribute);
                break;
            }

            if (method.Name == "For" && method.IsExtensionMethod && method.Parameters.Length == 2 && IsCore(method.Parameters[0].Type as INamedTypeSymbol, "ApiCaller"))
            {
                passed.Add(method.Parameters.Last().Type);
            }
            else if (method.Name == "With" && IsCore(method.ContainingType, "ApiCaller") && method.TypeArguments.Length == 1)
            {
                passed.Add(method.TypeArguments[0]);
            }
            else if (!(method.Name == "Query" && IsCore(method.ContainingType, "ApiCaller"))
                && !(QueryMembers.Contains(method.Name) && IsCore(method.ContainingType, "ApiQuery"))
                && !(IsGeneratedOperation(method) && IsCore(method.ReturnType as INamedTypeSymbol, "ApiQuery")))
            {
                return;
            }

            current = Receiver(link);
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
