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
/// when the model is built (LMG032); a declaration that implements <c>IConfigureApi</c> for another type than its context,
/// or a context that implements it for itself while an API class declares it, whose <c>ConfigureApi</c> is never called
/// (LMG037); and, once the compilation is complete, the navigations of the context's entity types to types without a
/// set that the configuration does not hide (LMG033). Only the declarations that get generated code are checked.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ConfigureApiAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
    [
        DiagnosticDescriptors.ConfigureApiLambdaNotProperty,
        DiagnosticDescriptors.NavigationToTypeWithoutSet,
        DiagnosticDescriptors.ConfigureApiForAnotherContext,
    ];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();

        // A declaration in a generated-code file is checked as any other, as HookClassAnalyzer explains.
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.RegisterOperationAction(AnalyzeLambda, OperationKind.Invocation);
        context.RegisterCompilationStartAction(static start =>
        {
            var contexts = new ConcurrentBag<(INamedTypeSymbol Declaration, INamedTypeSymbol Context)>();
            var hides = new ConcurrentBag<HideCall>();
            start.RegisterSymbolAction(symbol => CollectContext(symbol, contexts), SymbolKind.NamedType);
            start.RegisterOperationAction(operation => CollectHide(operation, hides), OperationKind.Invocation);
            start.RegisterCompilationEndAction(end => ReportNavigations(end, contexts, hides));
        });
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
    /// Collects a declaration that gets generated code with its context, and reports LMG037 at it. A declaration the drop
    /// rule refuses gets its own error and no generated code, so its configuration is never read.
    /// </summary>
    private static void CollectContext(SymbolAnalysisContext context, ConcurrentBag<(INamedTypeSymbol Declaration, INamedTypeSymbol Context)> contexts)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        foreach (var (declaration, declared) in ContextDeclarations.Generated(context.Compilation))
        {
            if (!SymbolEqualityComparer.Default.Equals(declaration, type))
            {
                continue;
            }

            contexts.Add((declaration, declared));

            // Only IConfigureApi<TContext> of the declaration for the context it declares is called; any other, its own
            // or a base class's, would be ignored, and everything it hides exposed.
            foreach (var candidate in ConfigureApiInterfaces(declaration))
            {
                if (!SymbolEqualityComparer.Default.Equals(candidate.TypeArguments[0], declared))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        DiagnosticDescriptors.ConfigureApiForAnotherContext,
                        declaration.Locations[0],
                        DiagnosticDescriptors.ConfigureApiFault(declaration.Name, declared.Name, candidate.TypeArguments[0].Name)));
                }
            }

            // In the API-class form the context's own ConfigureApi, from source or metadata, is not called either.
            if (!SymbolEqualityComparer.Default.Equals(declaration, declared)
                && ConfigureApiInterfaces(declared).Any(c => SymbolEqualityComparer.Default.Equals(c.TypeArguments[0], declared)))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.ConfigureApiForAnotherContext,
                    declaration.Locations[0],
                    DiagnosticDescriptors.ConfigureApiFault(declaration.Name, declared.Name, configured: null)));
            }
        }
    }

    /// <summary>
    /// Lists the core's <c>IConfigureApi&lt;T&gt;</c> interfaces a type implements, directly or through a base class.
    /// </summary>
    private static IEnumerable<INamedTypeSymbol> ConfigureApiInterfaces(INamedTypeSymbol type)
        => type.AllInterfaces.Where(static i => i.IsCoreInterface() && i.Name == KnownNames.ConfigureApi);

    /// <summary>
    /// Collects a readable <c>Hide</c> call with the method it is written in: the method around the local functions and
    /// lambdas that contain it, so that a call in either still counts for the <c>ConfigureApi</c> that declares them.
    /// </summary>
    private static void CollectHide(OperationAnalysisContext context, ConcurrentBag<HideCall> hides)
    {
        var invocation = (IInvocationOperation)context.Operation;
        var method = invocation.TargetMethod;
        if (!IsConfigurationCall(method)
            || method.Name != "Hide"
            || invocation.Arguments.Length != 1
            || invocation.Arguments[0].Syntax is not ArgumentSyntax { Expression: LambdaExpressionSyntax lambda }
            || ReadProperty(lambda, invocation.SemanticModel!, context.CancellationToken) is not { } property)
        {
            return;
        }

        var owner = invocation.SemanticModel!.GetEnclosingSymbol(invocation.Syntax.SpanStart, context.CancellationToken);
        while (owner is IMethodSymbol { MethodKind: MethodKind.LocalFunction or MethodKind.AnonymousFunction })
        {
            owner = owner.ContainingSymbol;
        }

        if (owner is not IMethodSymbol writtenIn)
        {
            return;
        }

        // Hide(db => db.Set) takes an expression returning the set; Hide<TEntity>(e => e.Navigation) one returning object.
        var isNavigation = method.Parameters[0].Type is INamedTypeSymbol { TypeArguments.Length: 1 } expression
            && expression.TypeArguments[0] is INamedTypeSymbol { TypeArguments.Length: 2 } function
            && function.TypeArguments[1].SpecialType == SpecialType.System_Object;
        hides.Add(new HideCall(writtenIn.OriginalDefinition, method.TypeArguments[0], isNavigation ? property : null));
    }

    private static void ReportNavigations(
        CompilationAnalysisContext context,
        ConcurrentBag<(INamedTypeSymbol Declaration, INamedTypeSymbol Context)> contexts,
        ConcurrentBag<HideCall> hides)
    {
        foreach (var (declaration, type) in contexts.Distinct())
        {
            // Only the calls in the ConfigureApi the model calls run when it is built, wherever that is declared: the
            // declaration's for its context, which in the first form is the context's own.
            declaration.ConfiguresApi(type, out var implementation);
            var configure = implementation?.OriginalDefinition;
            var configured = configure is null
                ? []
                : hides.Where(h => SymbolEqualityComparer.Default.Equals(h.WrittenIn, configure)).ToList();
            var hiddenSets = new HashSet<ITypeSymbol>(configured.Where(static h => h.Navigation is null).Select(static h => h.Entity), SymbolEqualityComparer.Default);
            foreach (var (_, entity) in ModelReader.ExposedEntities(type, out var entityTypes))
            {
                if (hiddenSets.Contains(entity))
                {
                    continue;
                }

                foreach (var (property, target) in NavigationsWithoutSet(type, entity, entityTypes))
                {
                    if (configured.Any(h => h.Navigation is { } hidden
                        && SymbolEqualityComparer.Default.Equals(hidden.OriginalDefinition, property.OriginalDefinition)
                        && IsOrDerivesFrom(entity, h.Entity)))
                    {
                        continue;
                    }

                    // On the declaration, which the message does not name, so that the place does not depend on the
                    // document that declares the entity, and is in this compilation when the context is not.
                    context.ReportDiagnostic(Diagnostic.Create(
                        DiagnosticDescriptors.NavigationToTypeWithoutSet,
                        declaration.Locations[0],
                        entity.Name,
                        property.Name,
                        target.Name));
                }
            }
        }
    }

    /// <summary>
    /// Lists the candidate navigations of an entity that lead to a type that is not an entity type of the context, with
    /// that type. A type derived from an entity type without a set of its own counts as without a set: the generator
    /// registers navigations to the exact types of the sets only, so startup leaves such a navigation out.
    /// </summary>
    private static IEnumerable<(IPropertySymbol Property, ITypeSymbol Target)> NavigationsWithoutSet(INamedTypeSymbol context, INamedTypeSymbol entity, HashSet<ITypeSymbol> entityTypes)
    {
        foreach (var property in ModelReader.CandidateProperties(entity))
        {
            var type = property.Type.WithNullableAnnotation(NullableAnnotation.None);
            var target = ModelReader.ElementType(type) ?? type;
            if (IsNavigationTarget(target, context, property)
                && !entityTypes.Contains(target))
            {
                yield return (property, target);
            }
        }
    }

    /// <summary>
    /// Tells whether EF Core would take a property type as an entity type by convention: a class declared in the
    /// context's assembly or in the assembly of the property, and not marked owned or complex. Classes of other
    /// assemblies, such as spatial types, are more often mapped as scalars, so they are not taken.
    /// </summary>
    private static bool IsNavigationTarget(ITypeSymbol type, INamedTypeSymbol context, IPropertySymbol property)
        => type is INamedTypeSymbol { TypeKind: TypeKind.Class, SpecialType: SpecialType.None } named
            && (SymbolEqualityComparer.Default.Equals(named.ContainingAssembly, context.ContainingAssembly)
                || SymbolEqualityComparer.Default.Equals(named.ContainingAssembly, property.ContainingAssembly))
            && !named.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() is KnownNames.OwnedAttribute or KnownNames.ComplexTypeAttribute);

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
    /// Tells whether a method is <c>Hide</c> or <c>NestedOnly</c> of the core's <c>ApiConfiguration&lt;TContext&gt;</c>.
    /// </summary>
    private static bool IsConfigurationCall(IMethodSymbol method)
        => method.Name is "Hide" or "NestedOnly"
            && method.ContainingType is { Name: KnownNames.ApiConfiguration, Arity: 1 } configuration
            && CoreTypes.IsCoreNamespace(configuration.ContainingNamespace);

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

    /// <summary>
    /// A readable <c>Hide</c> call: the method it is written in, the entity type argument, and the hidden navigation, or
    /// <see langword="null"/> when it hides the set of the entity type.
    /// </summary>
    private sealed record HideCall(IMethodSymbol WrittenIn, ITypeSymbol Entity, IPropertySymbol? Navigation);
}
