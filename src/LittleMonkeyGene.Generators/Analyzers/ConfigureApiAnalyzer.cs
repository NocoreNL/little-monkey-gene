using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace LittleMonkeyGene.Generators.Analyzers;

/// <summary>
/// Checks the API configuration of a context: the lambdas passed to <c>ApiConfiguration</c>, which the core reads once
/// when the model is built (LMG032), and the navigations of the context's entity types to types without a set that the
/// configuration does not hide (LMG033).
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ConfigureApiAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
    [
        DiagnosticDescriptors.ConfigureApiLambdaNotProperty,
        DiagnosticDescriptors.NavigationToTypeWithoutSet,
    ];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterOperationAction(AnalyzeLambda, OperationKind.Invocation);
        context.RegisterSymbolStartAction(StartContext, SymbolKind.NamedType);
    }

    /// <summary>
    /// Reports a lambda passed to <c>Hide</c> or <c>NestedOnly</c> that the core would refuse when the model is built.
    /// </summary>
    private static void AnalyzeLambda(OperationAnalysisContext context)
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (!IsConfigurationCall(invocation.TargetMethod)
            || invocation.Arguments.Length != 1
            || invocation.Arguments[0].Syntax is not ArgumentSyntax { Expression: LambdaExpressionSyntax lambda }
            || ReadProperty(lambda, invocation.SemanticModel!, context.CancellationToken) is not null)
        {
            // An expression that is not a lambda written in place cannot be read here; startup checks it.
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.ConfigureApiLambdaNotProperty, lambda.GetLocation(), lambda.ToString()));
    }

    /// <summary>
    /// For a marked context, collects the <c>Hide</c> calls of its <c>ConfigureApi</c> and, at the end, reports the
    /// navigations to types without a set that they do not hide.
    /// </summary>
    private static void StartContext(SymbolStartAnalysisContext start)
    {
        var type = (INamedTypeSymbol)start.Symbol;
        if (!type.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() == KnownNames.ApiContextAttribute)
            || !ModelReader.GetsGeneratedCode(type))
        {
            // Without a marked context there is nothing to compare with, as for LMG001.
            return;
        }

        var hiddenSets = new ConcurrentBag<ITypeSymbol>();
        var hiddenNavigations = new ConcurrentBag<(ITypeSymbol Entity, IPropertySymbol Property)>();
        if (ConfigureApiMethod(type) is { } configure)
        {
            start.RegisterOperationAction(
                context => CollectHides(context, type, configure, hiddenSets, hiddenNavigations),
                OperationKind.Invocation);
        }

        start.RegisterSymbolEndAction(end => ReportNavigations(end, type, hiddenSets, hiddenNavigations));
    }

    private static void CollectHides(
        OperationAnalysisContext context,
        INamedTypeSymbol type,
        IMethodSymbol configure,
        ConcurrentBag<ITypeSymbol> hiddenSets,
        ConcurrentBag<(ITypeSymbol Entity, IPropertySymbol Property)> hiddenNavigations)
    {
        var invocation = (IInvocationOperation)context.Operation;
        var method = invocation.TargetMethod;

        // Only the calls in ConfigureApi run when the model is built.
        if (!SymbolEqualityComparer.Default.Equals(context.ContainingSymbol, configure)
            || !IsConfigurationCall(method)
            || method.Name != "Hide"
            || !SymbolEqualityComparer.Default.Equals(method.ContainingType.TypeArguments[0], type)
            || invocation.Arguments.Length != 1
            || invocation.Arguments[0].Syntax is not ArgumentSyntax { Expression: LambdaExpressionSyntax lambda }
            || ReadProperty(lambda, invocation.SemanticModel!, context.CancellationToken) is not { } property)
        {
            return;
        }

        // Hide(db => db.Set) takes an expression returning the set; Hide<TEntity>(e => e.Navigation) one returning object.
        var entity = method.TypeArguments[0];
        if (method.Parameters[0].Type is INamedTypeSymbol { TypeArguments.Length: 1 } expression
            && expression.TypeArguments[0] is INamedTypeSymbol { TypeArguments.Length: 2 } function
            && function.TypeArguments[1].SpecialType == SpecialType.System_Object)
        {
            hiddenNavigations.Add((entity, property));
        }
        else
        {
            hiddenSets.Add(entity);
        }
    }

    private static void ReportNavigations(
        SymbolAnalysisContext context,
        INamedTypeSymbol type,
        ConcurrentBag<ITypeSymbol> hiddenSets,
        ConcurrentBag<(ITypeSymbol Entity, IPropertySymbol Property)> hiddenNavigations)
    {
        var hidden = new HashSet<ITypeSymbol>(hiddenSets, SymbolEqualityComparer.Default);
        foreach (var (_, entity) in ModelReader.ExposedEntities(type, out var entityTypes))
        {
            if (hidden.Contains(entity))
            {
                continue;
            }

            foreach (var (property, target) in NavigationsWithoutSet(entity, entityTypes))
            {
                if (hiddenNavigations.Any(h => SymbolEqualityComparer.Default.Equals(h.Property.OriginalDefinition, property.OriginalDefinition) && IsOrDerivesFrom(entity, h.Entity)))
                {
                    continue;
                }

                var location = property.Locations.FirstOrDefault(static l => l.IsInSource) ?? type.Locations[0];
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.NavigationToTypeWithoutSet,
                    location,
                    entity.Name,
                    property.Name,
                    target.Name));
            }
        }
    }

    /// <summary>
    /// Lists the public properties of an entity, its own and inherited, that EF Core would map as navigations to a type
    /// that is not an entity type of the context, with that type.
    /// </summary>
    private static IEnumerable<(IPropertySymbol Property, ITypeSymbol Target)> NavigationsWithoutSet(INamedTypeSymbol entity, HashSet<ITypeSymbol> entityTypes)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (INamedTypeSymbol? current = entity; current is not null; current = current.BaseType)
        {
            foreach (var member in current.GetMembers())
            {
                if (member is not IPropertySymbol { IsStatic: false, IsIndexer: false } property
                    || !seen.Add(property.Name)
                    || property.DeclaredAccessibility != Accessibility.Public
                    || property.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() == KnownNames.NotMappedAttribute))
                {
                    continue;
                }

                var type = property.Type.WithNullableAnnotation(NullableAnnotation.None);
                var target = ModelReader.ElementType(type) ?? type;
                if (IsNavigationTarget(target) && !entityTypes.Contains(target))
                {
                    yield return (property, target);
                }
            }
        }
    }

    /// <summary>
    /// Tells whether EF Core would take a property type as an entity type by convention: a class of the application's
    /// own, not a framework type, and not marked owned or complex.
    /// </summary>
    private static bool IsNavigationTarget(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol { TypeKind: TypeKind.Class, SpecialType: SpecialType.None } named
            || named.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() is KnownNames.OwnedAttribute or KnownNames.ComplexTypeAttribute))
        {
            return false;
        }

        var root = named.ContainingNamespace;
        while (root is { ContainingNamespace.IsGlobalNamespace: false })
        {
            root = root.ContainingNamespace;
        }

        return root is null || root.IsGlobalNamespace || root.Name is not ("System" or "Microsoft");
    }

    private static bool IsOrDerivesFrom(ITypeSymbol type, ITypeSymbol candidate)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, candidate))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns the method that implements <c>IConfigureApi&lt;TContext&gt;.ConfigureApi</c> for the context itself.
    /// </summary>
    private static IMethodSymbol? ConfigureApiMethod(INamedTypeSymbol context)
    {
        foreach (var candidate in context.AllInterfaces)
        {
            if (candidate.IsCoreInterface()
                && candidate.Name == KnownNames.ConfigureApi
                && SymbolEqualityComparer.Default.Equals(candidate.TypeArguments[0], context))
            {
                foreach (var member in candidate.GetMembers("ConfigureApi"))
                {
                    if (context.FindImplementationForInterfaceMember(member) is IMethodSymbol implementation)
                    {
                        return implementation;
                    }
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Tells whether a method is <c>Hide</c> or <c>NestedOnly</c> of the core's <c>ApiConfiguration&lt;TContext&gt;</c>.
    /// </summary>
    private static bool IsConfigurationCall(IMethodSymbol method)
        => method.Name is "Hide" or "NestedOnly"
            && method.ContainingType is { Name: KnownNames.ApiConfiguration, Arity: 1 } configuration
            && configuration.ContainingNamespace is { Name: KnownNames.Namespace, ContainingNamespace.IsGlobalNamespace: true };

    /// <summary>
    /// Reads a lambda as the core does: a property access on the lambda's parameter, optionally cast to
    /// <see cref="object"/> once. Parentheses and the null-forgiving operator leave no trace in the expression tree.
    /// Returns the property, or <see langword="null"/> when the core would refuse the lambda.
    /// </summary>
    private static IPropertySymbol? ReadProperty(LambdaExpressionSyntax lambda, SemanticModel model, CancellationToken cancellationToken)
    {
        var parameter = lambda switch
        {
            SimpleLambdaExpressionSyntax simple => model.GetDeclaredSymbol(simple.Parameter, cancellationToken),
            ParenthesizedLambdaExpressionSyntax { ParameterList.Parameters.Count: 1 } parenthesized =>
                model.GetDeclaredSymbol(parenthesized.ParameterList.Parameters[0], cancellationToken),
            _ => null,
        };
        if (parameter is null || lambda.Body is not ExpressionSyntax body)
        {
            return null;
        }

        body = Unwrap(body);
        if (body is CastExpressionSyntax cast && model.GetTypeInfo(cast.Type, cancellationToken).Type is { SpecialType: SpecialType.System_Object })
        {
            body = Unwrap(cast.Expression);
        }

        return body is MemberAccessExpressionSyntax { RawKind: (int)SyntaxKind.SimpleMemberAccessExpression } access
            && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(Unwrap(access.Expression), cancellationToken).Symbol, parameter)
            && model.GetSymbolInfo(access, cancellationToken).Symbol is IPropertySymbol property
                ? property
                : null;
    }

    private static ExpressionSyntax Unwrap(ExpressionSyntax expression)
    {
        while (true)
        {
            switch (expression)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    expression = parenthesized.Expression;
                    break;
                case PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression } suppressed:
                    expression = suppressed.Operand;
                    break;
                default:
                    return expression;
            }
        }
    }
}
