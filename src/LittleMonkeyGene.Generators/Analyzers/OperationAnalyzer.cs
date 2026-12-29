using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace LittleMonkeyGene.Generators.Analyzers;

/// <summary>
/// Reports operation classes the generator cannot wire, operations whose shape the adapters cannot carry or that could
/// leak an entity past its filters, and reads inside operations that skip the filters.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class OperationAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
    [
        DiagnosticDescriptors.DuplicateOperation,
        DiagnosticDescriptors.OperationNameCollides,
        DiagnosticDescriptors.OperationResultNotAllowed,
        DiagnosticDescriptors.EntityInOperationRecord,
        DiagnosticDescriptors.OperationTypeNotSupported,
        DiagnosticDescriptors.OperationBindingNotEntity,
        DiagnosticDescriptors.OperationCannotBeRegistered,
        DiagnosticDescriptors.OperationTakesApi,
        DiagnosticDescriptors.NavigationOverApiQuery,
        DiagnosticDescriptors.FunctionUsesDbSet,
        DiagnosticDescriptors.OperationWithoutContext,
        DiagnosticDescriptors.TypedMethodsCollide,
    ];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();

        // An operation class in a generated-code file is checked as any other, as HookClassAnalyzer explains.
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.RegisterCompilationStartAction(static start =>
        {
            var index = new Lazy<OperationIndex>(() => OperationIndex.Build(start.Compilation));
            start.RegisterSymbolAction(symbol => AnalyzeType(symbol, index), SymbolKind.NamedType);
            start.RegisterOperationAction(operation => AnalyzeNavigation(operation, index), OperationKind.PropertyReference);
            start.RegisterOperationAction(AnalyzeDbSet, OperationKind.PropertyReference, OperationKind.FieldReference, OperationKind.Invocation);
        });
    }

    private static void AnalyzeType(SymbolAnalysisContext context, Lazy<OperationIndex> index)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (type.TypeKind is not (TypeKind.Class or TypeKind.Struct))
        {
            return;
        }

        var interfaces = type.OperationInterfaces().ToList();
        if (interfaces.Count == 0)
        {
            return;
        }

        var location = type.Locations[0];
        var reason = CannotBeRegistered(type, interfaces.Count);
        if (reason is not null)
        {
            context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.OperationCannotBeRegistered, location, type.Name, reason));
        }

        AnalyzeConstructors(context, type, location);
        if (interfaces.Count != 1)
        {
            return;
        }

        var (kind, implemented) = interfaces[0];
        var isFunction = OperationReader.IsFunction(kind);
        var arguments = implemented.TypeArguments;
        var bound = arguments.Length == 3 ? arguments[0] : null;
        var args = arguments[arguments.Length - 2];
        var result = arguments[arguments.Length - 1];
        if (isFunction && CoreTypes.IsCore(result, KnownNames.NoResult))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                DiagnosticDescriptors.OperationResultNotAllowed,
                location,
                type.Name,
                "is a function and returns NoResult; a function must return a value"));
        }
        else if (!isFunction && OperationTypeChecker.IsQueryable(result))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                DiagnosticDescriptors.OperationResultNotAllowed,
                location,
                type.Name,
                "is an action and returns a query; actions are not composable, so return an IReadOnlyList<T> instead"));
        }

        // Without a marked context in this project, nothing is generated for operations and nothing is known of entities.
        var known = index.Value;
        if (known.Entities.Contexts.Count == 0)
        {
            if (reason is null)
            {
                context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.OperationWithoutContext, location, type.Name));
            }

            return;
        }

        foreach (var diagnostic in OperationTypeChecker.Check(type, implemented, isFunction, known.Entities))
        {
            context.ReportDiagnostic(diagnostic);
        }

        var model = known.Operations.FirstOrDefault(o => SymbolEqualityComparer.Default.Equals(o.Type, type)).Model;
        if (model is null)
        {
            return;
        }

        AnalyzeBinding(context, type, location, model, bound, known);
        AnalyzeName(context, type, location, model, bound, known);

        // Two operations collide only in a context that gets both; with IForContext they may each go to another.
        foreach (var (other, otherModel) in known.Operations)
        {
            if (!SymbolEqualityComparer.Default.Equals(other, type)
                && otherModel.Name == model.Name
                && otherModel.BoundType == model.BoundType
                && known.ShareAContext(type, other))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.DuplicateOperation,
                    location,
                    type.Name,
                    other.Name,
                    model.Name,
                    bound is null ? "without a binding" : $"bound to '{bound.Name}'"));
                break;
            }
        }

        AnalyzeMethod(context, type, location, known);
    }

    /// <summary>
    /// Reports an operation whose typed in-process method collides with another operation's in a context both belong
    /// to; the generator writes neither. A pair that LMG020 reports (the same name and binding) is left to it.
    /// </summary>
    private static void AnalyzeMethod(SymbolAnalysisContext context, INamedTypeSymbol type, Location location, OperationIndex known)
    {
        var reported = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var methods in known.Methods)
        {
            var own = methods.FirstOrDefault(m => SymbolEqualityComparer.Default.Equals(m.Type, type));
            if (own.Method is null)
            {
                continue;
            }

            foreach (var (other, otherModel, otherMethod) in methods)
            {
                if (!SymbolEqualityComparer.Default.Equals(other, type)
                    && !(otherModel.Name == own.Model.Name && otherModel.BoundType == own.Model.BoundType)
                    && otherMethod.CollidesWith(own.Method)
                    && reported.Add(other))
                {
                    context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.TypedMethodsCollide, location, type.Name, other.Name, own.Method.Name));
                }
            }
        }
    }

    /// <summary>
    /// Returns why generated code does not wire an operation class, or <see langword="null"/>. The structural faults of
    /// <see cref="Wiring"/> come first; sealed and a public constructor are this rule's policy only, as the generator
    /// still wires such a class.
    /// </summary>
    private static string? CannotBeRegistered(INamedTypeSymbol type, int interfaces)
    {
        var structural = Wiring.Faults(type).Select(static f => Reason(f)).FirstOrDefault(static r => r is not null);
        if (structural is not null)
        {
            return structural;
        }

        if (!type.IsSealed)
        {
            return "is not sealed";
        }

        if (!type.InstanceConstructors.Any(static c => c.DeclaredAccessibility == Accessibility.Public))
        {
            return "has no public constructor";
        }

        return interfaces > 1 ? $"implements {interfaces} operation interfaces" : null;
    }

    /// <summary>
    /// Words a structural fault for LMG026, or returns <see langword="null"/> for one the rule does not name.
    /// </summary>
    private static string? Reason(WiringFault fault)
        => fault switch
        {
            WiringFault.Struct => "is a struct",
            WiringFault.Abstract => "is abstract",
            WiringFault.Generic => "is generic",
            WiringFault.NotNameable => "is private, protected or file-local, or nested in such a type, so generated code cannot name it",
            _ => null,
        };

    private static void AnalyzeConstructors(SymbolAnalysisContext context, INamedTypeSymbol type, Location location)
    {
        foreach (var constructor in type.InstanceConstructors)
        {
            foreach (var parameter in constructor.Parameters)
            {
                if (TakesApi(parameter.Type))
                {
                    var syntax = parameter.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(context.CancellationToken);
                    context.ReportDiagnostic(Diagnostic.Create(
                        DiagnosticDescriptors.OperationTakesApi,
                        syntax?.GetLocation() ?? location,
                        type.Name,
                        parameter.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
                }
            }
        }
    }

    private static bool TakesApi(ITypeSymbol type)
    {
        static bool IsApi(INamedTypeSymbol? candidate)
            => CoreTypes.IsCore(candidate, KnownNames.ApiInterface) || CoreTypes.IsCore(candidate, KnownNames.ApiCaller) || CoreTypes.IsCore(candidate, KnownNames.ApiCallerInterface)
                || (candidate is { Name: "IDbContextFactory", TypeArguments.Length: 1 } && candidate.ContainingNamespace.ToDisplayString() == KnownNames.EntityFrameworkCoreNamespace);

        return IsApi(type as INamedTypeSymbol) || type.AllInterfaces.Any(IsApi);
    }

    /// <summary>
    /// Reports an operation the generator gives to no marked context: one bound to a type that is no entity of one, or
    /// whose bound and result entity types belong to different contexts. <c>OperationEmitter.Of</c> decides it with the
    /// same <c>OperationEmitter.BelongsTo</c>. An operation limited with <c>IForContext</c> is compared with the declared
    /// contexts it names only; one that names no declared context is left to LMG041.
    /// </summary>
    private static void AnalyzeBinding(SymbolAnalysisContext context, INamedTypeSymbol type, Location location, OperationModel model, ITypeSymbol? bound, OperationIndex known)
    {
        var entities = known.Entities;
        if (entities.Contexts.Any(c => OperationEmitter.BelongsTo(model, c.Context, c.EntityTypes, entities.EntityNames)))
        {
            return;
        }

        string reason;
        if (model.Contexts.Count == 0)
        {
            reason = model.BoundType is not null && !entities.EntityNames.Contains(model.BoundType)
                ? $"is bound to '{bound!.Name}', which is not an entity set of a marked context in this project"
                : $"is bound to '{bound!.Name}' and returns '{OperationModel.SimpleName(model.ResultElementType)}', entities of different marked contexts";
        }
        else
        {
            // The declared contexts the marker names, in the order it lists them.
            var named = type.ForContexts()
                .Select(static c => c.FullName())
                .Distinct()
                .Select(n => entities.Contexts.FirstOrDefault(c => c.Context == n))
                .OfType<ContextEntities>()
                .ToList();
            if (named.Count == 0)
            {
                return;
            }

            var limitedTo = string.Join(" or ", named.Select(static c => c.Name)) + (named.Count == 1 ? ", the context it is limited to" : ", the contexts it is limited to");
            var result = model.ResultElementType;
            reason = model.BoundType is not null && !named.Any(c => c.EntityTypes.Contains(model.BoundType))
                ? $"is bound to '{bound!.Name}', which is not an entity of {limitedTo}"
                : entities.EntityNames.Contains(result) && !named.Any(c => c.EntityTypes.Contains(result))
                    ? $"returns '{OperationModel.SimpleName(result)}', which is not an entity of {limitedTo}"
                    : $"is bound to '{bound!.Name}' and returns '{OperationModel.SimpleName(result)}', entities of different marked contexts";
        }

        context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.OperationBindingNotEntity, location, type.Name, reason));
    }

    /// <summary>
    /// Reports an operation name that a URL or a root field could read as something else: a reserved segment, a set
    /// name for an unbound operation, a property of the bound type for a bound one. Names are compared ignoring case,
    /// because the GraphQL field names are camel-cased. An unbound operation is compared with the sets of the contexts
    /// that get it only (<see cref="OperationIndex.ContextsOf"/>).
    /// </summary>
    private static void AnalyzeName(SymbolAnalysisContext context, INamedTypeSymbol type, Location location, OperationModel model, ITypeSymbol? bound, OperationIndex known)
    {
        string? collision = null;
        if (model.Name.StartsWith("$", StringComparison.Ordinal))
        {
            collision = "a reserved OData segment";
        }
        else if (bound is null && known.ContextsOf(type).SelectMany(static c => c.SetNames).FirstOrDefault(s => string.Equals(s, model.Name, StringComparison.OrdinalIgnoreCase)) is { } set)
        {
            collision = $"the entity set '{set}'";
        }
        else if (bound is INamedTypeSymbol boundType
            && OperationReader.Properties(boundType).FirstOrDefault(p => string.Equals(p.Name, model.Name, StringComparison.OrdinalIgnoreCase)) is { } property)
        {
            collision = $"the property '{property.Name}' of '{bound.Name}'";
        }

        if (collision is not null)
        {
            context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.OperationNameCollides, location, model.Name, type.Name, collision));
        }
    }

    /// <summary>
    /// Reports a navigation inside a lambda over <c>IApiQuery.Set</c> or <c>SetAsync</c>: the first hop of a member
    /// access chain whose type is an entity or a collection of one.
    /// </summary>
    private static void AnalyzeNavigation(OperationAnalysisContext context, Lazy<OperationIndex> index)
    {
        var reference = (IPropertyReferenceOperation)context.Operation;
        if (reference.Instance is null || index.Value.Entities.Contexts.Count == 0 || NavigationTarget(reference.Type, index.Value.Entities) is not { } target)
        {
            return;
        }

        if (OperationChain.Strip(reference.Instance, throughAwait: true) is IPropertyReferenceOperation outer && NavigationTarget(outer.Type, index.Value.Entities) is not null)
        {
            return;
        }

        for (var current = reference.Parent; current is not null; current = current.Parent)
        {
            if (current is IAnonymousFunctionOperation lambda && InvocationOf(lambda) is { } invocation && StartsAtApiQuery(invocation))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.NavigationOverApiQuery,
                    reference.Syntax.GetLocation(),
                    reference.Syntax.ToString(),
                    target.Name));
                return;
            }
        }
    }

    private static ITypeSymbol? NavigationTarget(ITypeSymbol? type, EntityHierarchy index)
    {
        if (type is null || type.SpecialType == SpecialType.System_String)
        {
            return null;
        }

        if (index.IsEntityLike(type))
        {
            return type;
        }

        var enumerable = type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Collections_Generic_IEnumerable_T } self
            ? self
            : type.AllInterfaces.FirstOrDefault(static i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);
        return enumerable is not null && index.IsEntityLike(enumerable.TypeArguments[0]) ? enumerable.TypeArguments[0] : null;
    }

    private static IInvocationOperation? InvocationOf(IAnonymousFunctionOperation lambda)
    {
        var current = lambda.Parent;
        while (current is IDelegateCreationOperation or IConversionOperation or IArgumentOperation or IParenthesizedOperation)
        {
            current = current.Parent;
        }

        return current as IInvocationOperation;
    }

    private static bool StartsAtApiQuery(IInvocationOperation invocation)
    {
        for (var receiver = OperationChain.Receiver(invocation);
            receiver is not null && OperationChain.Strip(receiver, throughAwait: true) is IInvocationOperation call;
            receiver = OperationChain.Receiver(call))
        {
            if (call.TargetMethod.Name is "Set" or "SetAsync" && CoreTypes.IsCore(call.TargetMethod.ContainingType, KnownNames.ApiQueryInterface))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Reports an expression of a <c>DbSet</c> type inside a function class. Actions use <c>ctx.Db</c> on purpose.
    /// </summary>
    private static void AnalyzeDbSet(OperationAnalysisContext context)
    {
        if (!IsDbSet(context.Operation.Type)
            || context.ContainingSymbol.ContainingType is not { } type
            || !type.OperationInterfaces().Any(static i => OperationReader.IsFunction(i.Kind)))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.FunctionUsesDbSet, context.Operation.Syntax.GetLocation(), type.Name));
    }

    private static bool IsDbSet(ITypeSymbol? type)
    {
        for (var current = type as INamedTypeSymbol; current is not null; current = current.BaseType)
        {
            if (CoreTypes.IsDbSet(current))
            {
                return true;
            }
        }

        return false;
    }
}
