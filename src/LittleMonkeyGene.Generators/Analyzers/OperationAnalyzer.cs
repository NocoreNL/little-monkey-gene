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
    private const string Unsupported = "the adapters cannot carry it; use a primitive, a non-flags enum, a non-generic record class of those, or an IReadOnlyList<T> or array of them";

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
    ];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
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
        if (CannotBeRegistered(type, interfaces.Count) is { } reason)
        {
            context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.OperationCannotBeRegistered, location, type.Name, reason));
        }

        AnalyzeConstructors(context, type, location);
        if (interfaces.Count != 1)
        {
            return;
        }

        var (kind, implemented) = interfaces[0];
        var isFunction = IsFunction(kind);
        var arguments = implemented.TypeArguments;
        var bound = arguments.Length == 3 ? arguments[0] : null;
        var args = arguments[arguments.Length - 2];
        var result = arguments[arguments.Length - 1];
        if (isFunction && IsCore(result, KnownNames.NoResult))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                DiagnosticDescriptors.OperationResultNotAllowed,
                location,
                type.Name,
                "is a function and returns NoResult; a function must return a value"));
        }
        else if (!isFunction && IsQueryable(result))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                DiagnosticDescriptors.OperationResultNotAllowed,
                location,
                type.Name,
                "is an action and returns a query; actions are not composable, so return an IReadOnlyList<T> instead"));
        }

        // Without a marked context in this project, nothing is generated for operations and nothing is known of entities.
        var known = index.Value;
        if (known.Contexts.Count == 0)
        {
            return;
        }

        var checker = new TypeChecker(context, type, location, known);
        checker.CheckArguments(args);
        checker.CheckResult(result, isFunction);

        var model = known.Operations.FirstOrDefault(o => SymbolEqualityComparer.Default.Equals(o.Type, type)).Model;
        if (model is null)
        {
            return;
        }

        AnalyzeBinding(context, type, location, model, bound, known);
        AnalyzeName(context, type, location, model, bound, known);
        foreach (var (other, otherModel) in known.Operations)
        {
            if (!SymbolEqualityComparer.Default.Equals(other, type)
                && otherModel.Name == model.Name
                && otherModel.BoundType == model.BoundType)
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
    }

    private static string? CannotBeRegistered(INamedTypeSymbol type, int interfaces)
    {
        if (type.TypeKind == TypeKind.Struct)
        {
            return "is a struct";
        }

        if (type.IsAbstract)
        {
            return "is abstract";
        }

        if (type.IsOpenGeneric())
        {
            return "is generic";
        }

        if (!type.IsAccessibleFromAssembly())
        {
            return "is private, protected or file-local, or nested in such a type, so generated code cannot name it";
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
            => IsCore(candidate, "IApi") || IsCore(candidate, "ApiCaller") || IsCore(candidate, "IApiCaller")
                || (candidate is { Name: "IDbContextFactory", TypeArguments.Length: 1 } && candidate.ContainingNamespace.ToDisplayString() == "Microsoft.EntityFrameworkCore");

        return IsApi(type as INamedTypeSymbol) || type.AllInterfaces.Any(IsApi);
    }

    /// <summary>
    /// Reports an operation the generator gives to no marked context: one bound to a type that is no entity of one, or
    /// whose bound and result entity types belong to different contexts. This mirrors <c>OperationEmitter.Of</c>.
    /// </summary>
    private static void AnalyzeBinding(SymbolAnalysisContext context, INamedTypeSymbol type, Location location, OperationModel model, ITypeSymbol? bound, OperationIndex known)
    {
        var resultIsEntity = known.EntityNames.Contains(model.ResultElementType);
        if (known.Contexts.Any(c => (model.BoundType is null || c.EntityTypes.Contains(model.BoundType)) && (!resultIsEntity || c.EntityTypes.Contains(model.ResultElementType))))
        {
            return;
        }

        var reason = model.BoundType is not null && !known.EntityNames.Contains(model.BoundType)
            ? $"is bound to '{bound!.Name}', which is not an entity set of a marked context in this project"
            : $"is bound to '{bound!.Name}' and returns '{OperationModel.SimpleName(model.ResultElementType)}', entities of different marked contexts";
        context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.OperationBindingNotEntity, location, type.Name, reason));
    }

    /// <summary>
    /// Reports an operation name that a URL or a root field could read as something else. Names are compared ignoring
    /// case, because the GraphQL field names are camel-cased.
    /// </summary>
    private static void AnalyzeName(SymbolAnalysisContext context, INamedTypeSymbol type, Location location, OperationModel model, ITypeSymbol? bound, OperationIndex known)
    {
        string? collision = null;
        if (model.Name.StartsWith("$", StringComparison.Ordinal))
        {
            collision = "a reserved OData segment";
        }
        else if (known.Contexts.SelectMany(static c => c.SetNames).FirstOrDefault(s => string.Equals(s, model.Name, StringComparison.OrdinalIgnoreCase)) is { } set)
        {
            collision = $"the entity set '{set}'";
        }
        else if (bound is not null && Properties(bound).FirstOrDefault(p => string.Equals(p, model.Name, StringComparison.OrdinalIgnoreCase)) is { } property)
        {
            collision = $"the property '{property}' of '{bound.Name}'";
        }

        if (collision is not null)
        {
            context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.OperationNameCollides, location, model.Name, type.Name, collision));
        }
    }

    private static IEnumerable<string> Properties(ITypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            foreach (var member in current.GetMembers())
            {
                if (member is IPropertySymbol { IsStatic: false, IsIndexer: false, DeclaredAccessibility: Accessibility.Public } property)
                {
                    yield return property.Name;
                }
            }
        }
    }

    /// <summary>
    /// Reports a navigation inside a lambda over <c>IApiQuery.Set</c> or <c>SetAsync</c>: the first hop of a member
    /// access chain whose type is an entity or a collection of one.
    /// </summary>
    private static void AnalyzeNavigation(OperationAnalysisContext context, Lazy<OperationIndex> index)
    {
        var reference = (IPropertyReferenceOperation)context.Operation;
        if (reference.Instance is null || index.Value.Contexts.Count == 0 || NavigationTarget(reference.Type, index.Value) is not { } target)
        {
            return;
        }

        if (Strip(reference.Instance) is IPropertyReferenceOperation outer && NavigationTarget(outer.Type, index.Value) is not null)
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

    private static ITypeSymbol? NavigationTarget(ITypeSymbol? type, OperationIndex index)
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
        for (var receiver = Receiver(invocation); receiver is IInvocationOperation call; receiver = Receiver(call))
        {
            if (call.TargetMethod.Name is "Set" or "SetAsync" && IsCore(call.TargetMethod.ContainingType, "IApiQuery"))
            {
                return true;
            }
        }

        return false;
    }

    private static IOperation? Receiver(IInvocationOperation invocation)
    {
        var receiver = invocation.Instance ?? (invocation.TargetMethod.IsExtensionMethod && invocation.Arguments.Length > 0 ? invocation.Arguments[0].Value : null);
        return receiver is null ? null : Strip(receiver);
    }

    private static IOperation Strip(IOperation operation)
    {
        while (true)
        {
            switch (operation)
            {
                case IConversionOperation conversion:
                    operation = conversion.Operand;
                    break;
                case IParenthesizedOperation parenthesized:
                    operation = parenthesized.Operand;
                    break;
                case IAwaitOperation awaited:
                    operation = awaited.Operation;
                    break;
                default:
                    return operation;
            }
        }
    }

    /// <summary>
    /// Reports an expression of a <c>DbSet</c> type inside a function class. Actions use <c>ctx.Db</c> on purpose.
    /// </summary>
    private static void AnalyzeDbSet(OperationAnalysisContext context)
    {
        if (!IsDbSet(context.Operation.Type)
            || context.ContainingSymbol.ContainingType is not { } type
            || !type.OperationInterfaces().Any(static i => IsFunction(i.Kind)))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.FunctionUsesDbSet, context.Operation.Syntax.GetLocation(), type.Name));
    }

    private static bool IsDbSet(ITypeSymbol? type)
    {
        for (var current = type as INamedTypeSymbol; current is not null; current = current.BaseType)
        {
            if (current is { Name: "DbSet", TypeArguments.Length: 1 } && current.ContainingNamespace.ToDisplayString() == "Microsoft.EntityFrameworkCore")
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsFunction(OperationInterface kind)
        => kind is not (OperationInterface.Action or OperationInterface.BoundAction or OperationInterface.CollectionAction);

    private static bool IsQueryable(ITypeSymbol type)
        => type is INamedTypeSymbol { TypeArguments.Length: 1 } named && named.OriginalDefinition.ToDisplayString() == "System.Linq.IQueryable<T>";

    private static bool IsCore(ITypeSymbol? type, string name)
        => type is INamedTypeSymbol named
            && named.OriginalDefinition.Name == name
            && named.ContainingNamespace is { Name: KnownNames.Namespace, ContainingNamespace.IsGlobalNamespace: true };

    /// <summary>
    /// Checks the argument and result types of one operation: whether the adapters can carry them (LMG024) and whether
    /// an entity type hides inside them (LMG023).
    /// </summary>
    private sealed class TypeChecker(SymbolAnalysisContext context, INamedTypeSymbol operation, Location location, OperationIndex index)
    {
        private readonly HashSet<ITypeSymbol> _visited = new(SymbolEqualityComparer.Default);

        /// <summary>
        /// Checks the arguments type: <c>NoArgs</c>, or a record class generated code can build, made of supported members.
        /// </summary>
        internal void CheckArguments(ITypeSymbol args)
        {
            if (OperationReader.IsNoArgs(args))
            {
                return;
            }

            if (args is INamedTypeSymbol record && OperationReader.IsRecordCandidate(record) && !index.IsEntityLike(record))
            {
                CheckRecord(record, input: true, "its arguments");
                return;
            }

            Refuse(args, "its arguments", "the arguments must be NoArgs or a non-generic record class made of supported members");
        }

        /// <summary>
        /// Checks the result type: <c>NoResult</c>, an entity, a query or a list of one, or a value made of supported members.
        /// </summary>
        internal void CheckResult(ITypeSymbol result, bool isFunction)
        {
            _visited.Clear();
            if (IsCore(result, KnownNames.NoResult))
            {
                return;
            }

            var value = Underlying(result);
            if (IsQueryable(value))
            {
                // An action returning a query is LMG022.
                var element = ((INamedTypeSymbol)value).TypeArguments[0];
                if (isFunction && !index.Entities.Contains(element))
                {
                    Refuse(value, "its result", "a query result must be over an entity type of a marked context");
                }

                return;
            }

            if (index.Entities.Contains(value) || (EntityList(value) is { } entity && index.Entities.Contains(entity)))
            {
                return;
            }

            CheckValue(result, input: false, "its result", allowCollection: true);
        }

        private static ITypeSymbol Underlying(ITypeSymbol type)
            => type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable ? nullable.TypeArguments[0] : type;

        /// <summary>
        /// Returns the element type of a collection the adapters carry: <c>IReadOnlyList&lt;T&gt;</c> or an array
        /// other than <c>byte[]</c>.
        /// </summary>
        private static ITypeSymbol? EntityList(ITypeSymbol type)
            => type switch
            {
                IArrayTypeSymbol { Rank: 1 } array when array.ElementType.SpecialType != SpecialType.System_Byte => array.ElementType,
                INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Collections_Generic_IReadOnlyList_T } list => list.TypeArguments[0],
                _ => null,
            };

        private static bool IsPrimitive(ITypeSymbol type)
        {
            switch (type.SpecialType)
            {
                case SpecialType.System_String:
                case SpecialType.System_Boolean:
                case SpecialType.System_Byte:
                case SpecialType.System_Int16:
                case SpecialType.System_Int32:
                case SpecialType.System_Int64:
                case SpecialType.System_Single:
                case SpecialType.System_Double:
                case SpecialType.System_Decimal:
                    return true;
            }

            if (type is IArrayTypeSymbol { Rank: 1, ElementType.SpecialType: SpecialType.System_Byte })
            {
                return true;
            }

            return type is INamedTypeSymbol { ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } }
                && type.Name is "Guid" or "DateTimeOffset" or "DateOnly" or "TimeOnly" or "TimeSpan";
        }

        private void CheckRecord(INamedTypeSymbol record, bool input, string where)
        {
            if (!_visited.Add(record))
            {
                return;
            }

            if (!OperationReader.SelectMembers(record, input, out var members) && input)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.OperationTypeNotSupported,
                    location,
                    operation.Name,
                    record.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                    where,
                    "generated code cannot build it; give it a public constructor whose parameters are its properties, or a public parameterless one"));
                return;
            }

            foreach (var (property, _) in members)
            {
                CheckValue(property.Type, input, $"the member '{record.Name}.{property.Name}'", allowCollection: true);
            }
        }

        private void CheckValue(ITypeSymbol type, bool input, string where, bool allowCollection)
        {
            var value = Underlying(type);
            if (index.IsEntityLike(value))
            {
                ReportEntity(value, where);
            }
            else if (IsPrimitive(value))
            {
                return;
            }
            else if (value.TypeKind == TypeKind.Enum)
            {
                if (value.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() == "System.FlagsAttribute"))
                {
                    Refuse(value, where, "the adapters cannot carry a flags enum");
                }
            }
            else if (allowCollection && EntityList(value) is { } element)
            {
                CheckValue(element, input, where, allowCollection: false);
            }
            else if (value is INamedTypeSymbol record && OperationReader.IsRecordCandidate(record))
            {
                CheckRecord(record, input, where);
            }
            else
            {
                Refuse(value, where, Unsupported);
            }
        }

        /// <summary>
        /// Reports a type the adapters cannot carry, or the entity type inside it when it has one.
        /// </summary>
        private void Refuse(ITypeSymbol type, string where, string reason)
        {
            if (FindEntity(type, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default)) is { } entity)
            {
                ReportEntity(entity, where);
                return;
            }

            context.ReportDiagnostic(Diagnostic.Create(
                DiagnosticDescriptors.OperationTypeNotSupported,
                location,
                operation.Name,
                type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                where,
                reason));
        }

        private void ReportEntity(ITypeSymbol entity, string where)
            => context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.EntityInOperationRecord, location, operation.Name, entity.Name, where));

        /// <summary>
        /// Finds an entity type anywhere inside a type: the type itself, its element or type arguments, or the members
        /// of a record it names, at any depth.
        /// </summary>
        private ITypeSymbol? FindEntity(ITypeSymbol type, HashSet<ITypeSymbol> seen)
        {
            if (index.IsEntityLike(type))
            {
                return type;
            }

            if (!seen.Add(type))
            {
                return null;
            }

            switch (type)
            {
                case IArrayTypeSymbol array:
                    return FindEntity(array.ElementType, seen);
                case INamedTypeSymbol named:
                    foreach (var argument in named.TypeArguments)
                    {
                        if (FindEntity(argument, seen) is { } inArgument)
                        {
                            return inArgument;
                        }
                    }

                    if (OperationReader.IsRecordCandidate(named))
                    {
                        OperationReader.SelectMembers(named, forInput: false, out var members);
                        foreach (var (property, _) in members)
                        {
                            if (FindEntity(property.Type, seen) is { } inMember)
                            {
                                return inMember;
                            }
                        }
                    }

                    return null;
                default:
                    return null;
            }
        }
    }
}
