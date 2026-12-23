using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace LittleMonkeyGene.Generators.Analyzers;

/// <summary>
/// Checks the body of a filter's <c>Scope</c> method while it is being written, so that mistakes that would
/// otherwise surface at startup are compile errors.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ScopeAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
    [
        DiagnosticDescriptors.ScopeLambdaNotProperty,
        DiagnosticDescriptors.ScopeWithoutEffect,
        DiagnosticDescriptors.ScopeMixed,
    ];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();

        // A filter's Scope in a generated-code file is checked as any other, as HookClassAnalyzer explains.
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.RegisterSyntaxNodeAction(AnalyzeMethod, SyntaxKind.MethodDeclaration);
    }

    private static void AnalyzeMethod(SyntaxNodeAnalysisContext context)
    {
        var declaration = (MethodDeclarationSyntax)context.Node;
        if (context.SemanticModel.GetDeclaredSymbol(declaration, context.CancellationToken) is not { IsStatic: true } method
            || ScopedEntity(method) is not { } entity)
        {
            return;
        }

        var places = false;
        var exceptions = false;
        foreach (var invocation in declaration.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol is not IMethodSymbol called
                || called.ContainingType is not { Name: KnownNames.FilterScope } scope
                || !CoreTypes.IsCoreNamespace(scope.ContainingNamespace))
            {
                continue;
            }

            switch (called.Name)
            {
                case "AtRoot":
                    places = true;
                    break;
                case "ExceptRoot":
                    exceptions = true;
                    break;
                case "Via":
                    places = true;
                    CheckLambda(context, invocation);
                    break;
                case "Except":
                    exceptions = true;
                    CheckLambda(context, invocation);
                    break;
            }
        }

        if (places && exceptions)
        {
            context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.ScopeMixed, declaration.Identifier.GetLocation()));
        }
        else if (!places && !exceptions && !ScopeEscapes(context, declaration, method))
        {
            var location = declaration.Parent is TypeDeclarationSyntax type ? type.Identifier.GetLocation() : declaration.Identifier.GetLocation();
            context.ReportDiagnostic(Diagnostic.Create(
                DiagnosticDescriptors.ScopeWithoutEffect,
                location,
                method.ContainingType.Name,
                entity.Name,
                "that lists nothing; remove IScoped to apply the filter everywhere"));
        }
    }

    /// <summary>
    /// Tells whether the scope parameter is used other than as the receiver of a <c>FilterScope</c> method: passed to a
    /// helper, stored, captured or extended. The body then cannot be proven to list nothing, so LMG003 stays silent.
    /// </summary>
    private static bool ScopeEscapes(SyntaxNodeAnalysisContext context, MethodDeclarationSyntax declaration, IMethodSymbol method)
    {
        if (method.Parameters.Length != 1)
        {
            return true;
        }

        var parameter = method.Parameters[0];
        foreach (var identifier in declaration.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            if (identifier.Identifier.ValueText != parameter.Name
                || !SymbolEqualityComparer.Default.Equals(context.SemanticModel.GetSymbolInfo(identifier, context.CancellationToken).Symbol, parameter))
            {
                continue;
            }

            var isScopeCall = identifier.Parent is MemberAccessExpressionSyntax access
                && access.Expression == identifier
                && access.Parent is InvocationExpressionSyntax invocation
                && context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol is IMethodSymbol { ContainingType.Name: KnownNames.FilterScope } called
                && CoreTypes.IsCoreNamespace(called.ContainingType.ContainingNamespace);
            if (!isScopeCall)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns the entity type when the method implements <c>IScoped&lt;T&gt;.Scope</c>.
    /// </summary>
    private static ITypeSymbol? ScopedEntity(IMethodSymbol method)
    {
        foreach (var candidate in method.ContainingType.AllInterfaces)
        {
            if (!candidate.IsCoreInterface() || candidate.Name != KnownNames.Scoped)
            {
                continue;
            }

            foreach (var member in candidate.GetMembers("Scope"))
            {
                if (SymbolEqualityComparer.Default.Equals(method.ContainingType.FindImplementationForInterfaceMember(member), method))
                {
                    return candidate.TypeArguments[0];
                }
            }
        }

        return null;
    }

    private static void CheckLambda(SyntaxNodeAnalysisContext context, InvocationExpressionSyntax invocation)
    {
        if (invocation.ArgumentList.Arguments.Count != 1)
        {
            return;
        }

        var argument = invocation.ArgumentList.Arguments[0].Expression;
        var parameter = argument switch
        {
            SimpleLambdaExpressionSyntax simple => simple.Parameter.Identifier.ValueText,
            ParenthesizedLambdaExpressionSyntax { ParameterList.Parameters.Count: 1 } parenthesized =>
                parenthesized.ParameterList.Parameters[0].Identifier.ValueText,
            _ => null,
        };
        var body = (argument as LambdaExpressionSyntax)?.Body;
        if (parameter is null
            || body is not MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax target }
            || target.Identifier.ValueText != parameter)
        {
            context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.ScopeLambdaNotProperty, argument.GetLocation()));
        }
    }
}
