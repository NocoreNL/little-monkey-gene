using LittleMonkeyGene.Generators.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LittleMonkeyGene.Generators;

/// <summary>
/// Checks the argument and result types of one operation: whether the adapters can carry them (LMG024) and whether an
/// entity type hides inside them (LMG023). The analyzer reports what it finds; the generator tells the core that the
/// result was checked at compile time only when it finds nothing, so a suppressed diagnostic leaves the core's own scan on.
/// </summary>
internal sealed class OperationTypeChecker
{
    private const string Unsupported = "the adapters cannot carry it; use a primitive, a non-flags enum, a non-generic record class of those, or an IReadOnlyList<T> or array of them";

    private readonly INamedTypeSymbol _operation;
    private readonly EntityHierarchy _entities;
    private readonly List<Diagnostic> _found = [];
    private readonly HashSet<ITypeSymbol> _visited = new(SymbolEqualityComparer.Default);
    private readonly bool _firstFailureOnly;
    private bool _failed;
    private Location _location;

    private OperationTypeChecker(INamedTypeSymbol operation, EntityHierarchy entities, bool firstFailureOnly)
    {
        _operation = operation;
        _entities = entities;
        _firstFailureOnly = firstFailureOnly;
        _location = firstFailureOnly ? Location.None : operation.Locations[0];
    }

    /// <summary>
    /// Checks the arguments and the result of an operation class that implements one operation interface.
    /// </summary>
    /// <param name="operation">The operation class.</param>
    /// <param name="implemented">The operation interface it implements.</param>
    /// <param name="isFunction">Whether the interface is a function interface.</param>
    /// <param name="entities">The entity types of the compilation.</param>
    /// <returns>The LMG023 and LMG024 diagnostics; empty when the types pass.</returns>
    internal static List<Diagnostic> Check(INamedTypeSymbol operation, INamedTypeSymbol implemented, bool isFunction, EntityHierarchy entities)
    {
        var checker = new OperationTypeChecker(operation, entities, firstFailureOnly: false);
        var arguments = implemented.TypeArguments;
        checker._location = TypeArgumentLocation(operation, implemented, arguments.Length - 2);
        checker.CheckArguments(arguments[arguments.Length - 2]);
        checker._visited.Clear();
        checker._location = TypeArgumentLocation(operation, implemented, arguments.Length - 1);
        checker.CheckResult(arguments[arguments.Length - 1], isFunction);
        return checker._found;
    }

    /// <summary>
    /// Tells whether the arguments and the result of an operation pass <see cref="Check"/>, without building diagnostics
    /// or locating syntax. It runs the same walk and stops at the first failure, so it is false exactly when
    /// <see cref="Check"/> returns anything.
    /// </summary>
    /// <param name="operation">The operation class.</param>
    /// <param name="implemented">The operation interface it implements.</param>
    /// <param name="isFunction">Whether the interface is a function interface.</param>
    /// <param name="entities">The entity types of the compilation.</param>
    /// <returns>Whether the types pass.</returns>
    internal static bool Passes(INamedTypeSymbol operation, INamedTypeSymbol implemented, bool isFunction, EntityHierarchy entities)
    {
        var checker = new OperationTypeChecker(operation, entities, firstFailureOnly: true);
        var arguments = implemented.TypeArguments;
        checker.CheckArguments(arguments[arguments.Length - 2]);
        if (checker._failed)
        {
            return false;
        }

        checker._visited.Clear();
        checker.CheckResult(arguments[arguments.Length - 1], isFunction);
        return !checker._failed;
    }

    /// <summary>
    /// Tells whether a type is <c>IQueryable&lt;T&gt;</c>.
    /// </summary>
    internal static bool IsQueryable(ITypeSymbol type)
        => type is INamedTypeSymbol { TypeArguments.Length: 1 } named && named.OriginalDefinition.ToDisplayString() == KnownNames.Queryable;

    /// <summary>
    /// Locates a type argument of the operation interface in the operation's base list, or else the class name.
    /// </summary>
    private static Location TypeArgumentLocation(INamedTypeSymbol operation, INamedTypeSymbol implemented, int index)
    {
        foreach (var reference in operation.DeclaringSyntaxReferences)
        {
            if (reference.GetSyntax() is not TypeDeclarationSyntax { BaseList: { } baseList })
            {
                continue;
            }

            foreach (var baseType in baseList.Types)
            {
                var name = baseType.Type switch
                {
                    QualifiedNameSyntax qualified => qualified.Right,
                    AliasQualifiedNameSyntax aliased => aliased.Name,
                    var other => other,
                };
                if (name is GenericNameSyntax generic
                    && generic.Identifier.ValueText == implemented.Name
                    && generic.TypeArgumentList.Arguments.Count == implemented.TypeArguments.Length)
                {
                    return generic.TypeArgumentList.Arguments[index].GetLocation();
                }
            }
        }

        return operation.Locations[0];
    }

    private static ITypeSymbol Underlying(ITypeSymbol type)
        => type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable ? nullable.TypeArguments[0] : type;

    /// <summary>
    /// Returns the element type of a collection the adapters carry: <c>IReadOnlyList&lt;T&gt;</c> or an array other
    /// than <c>byte[]</c>.
    /// </summary>
    private static ITypeSymbol? ElementOf(ITypeSymbol type)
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

    /// <summary>
    /// Checks the arguments type: <c>NoArgs</c>, or a record class generated code can build, made of supported members.
    /// </summary>
    private void CheckArguments(ITypeSymbol args)
    {
        if (OperationReader.IsNoArgs(args))
        {
            return;
        }

        if (args is INamedTypeSymbol record && OperationReader.IsRecordCandidate(record) && !_entities.IsEntityLike(record))
        {
            CheckRecord(record, input: true, "its arguments");
            return;
        }

        Refuse(args, "its arguments", "the arguments must be NoArgs or a non-generic record class made of supported members");
    }

    /// <summary>
    /// Checks the result type: <c>NoResult</c>, an entity, a query or a list of one, or a value made of supported members.
    /// </summary>
    private void CheckResult(ITypeSymbol result, bool isFunction)
    {
        if (CoreTypes.IsCore(result, KnownNames.NoResult))
        {
            return;
        }

        var value = Underlying(result);
        if (IsQueryable(value))
        {
            // An action returning a query is LMG022.
            var element = ((INamedTypeSymbol)value).TypeArguments[0];
            if (isFunction && !_entities.Entities.Contains(element))
            {
                Refuse(value, "its result", "a query result must be over an entity type of a marked context");
            }

            return;
        }

        if (_entities.Entities.Contains(value) || (ElementOf(value) is { } entity && _entities.Entities.Contains(entity)))
        {
            return;
        }

        CheckValue(result, input: false, "its result", allowCollection: true);
    }

    private void CheckRecord(INamedTypeSymbol record, bool input, string where)
    {
        if (!_visited.Add(record))
        {
            return;
        }

        // A public field is never described, so it must hide no entity and carry nothing.
        foreach (var field in OperationReader.Fields(record))
        {
            var member = $"the member '{record.Name}.{field.Name}'";
            if (FindEntity(field.Type, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default)) is { } entity)
            {
                ReportEntity(entity, member);
            }
            else
            {
                Report(
                    DiagnosticDescriptors.OperationTypeNotSupported,
                    field.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                    member,
                    "it is a field, and records are described by their properties only; make it a property");
            }

            if (_failed)
            {
                return;
            }
        }

        if (!OperationReader.SelectMembers(record, input, out var members) && input)
        {
            Report(
                DiagnosticDescriptors.OperationTypeNotSupported,
                record.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                where,
                "generated code cannot build it; give it a public constructor whose parameters are its properties, or a public parameterless one");
            return;
        }

        foreach (var (property, _) in members)
        {
            CheckValue(property.Type, input, $"the member '{record.Name}.{property.Name}'", allowCollection: true);
            if (_failed)
            {
                return;
            }
        }
    }

    private void CheckValue(ITypeSymbol type, bool input, string where, bool allowCollection)
    {
        var value = Underlying(type);
        if (_entities.IsEntityLike(value))
        {
            ReportEntity(value, where);
        }
        else if (IsPrimitive(value))
        {
            return;
        }
        else if (value.TypeKind == TypeKind.Enum)
        {
            if (value.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() == KnownNames.FlagsAttribute))
            {
                Refuse(value, where, "the adapters cannot carry a flags enum");
            }
        }
        else if (allowCollection && ElementOf(value) is { } element)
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

        Report(DiagnosticDescriptors.OperationTypeNotSupported, type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat), where, reason);
    }

    private void ReportEntity(ITypeSymbol entity, string where)
        => Report(DiagnosticDescriptors.EntityInOperationRecord, entity.Name, where);

    private void Report(DiagnosticDescriptor descriptor, params object[] arguments)
    {
        if (_firstFailureOnly)
        {
            _failed = true;
            return;
        }

        _found.Add(Diagnostic.Create(descriptor, _location, [_operation.Name, .. arguments]));
    }

    /// <summary>
    /// Finds an entity type anywhere inside a type: the type itself, its element or type arguments, or the public
    /// properties and fields of a type declared in the user's code (a class, struct or interface, abstract or generic too), at any depth.
    /// </summary>
    private ITypeSymbol? FindEntity(ITypeSymbol type, HashSet<ITypeSymbol> seen)
    {
        if (_entities.IsEntityLike(type))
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

                if (!OperationReader.IsLibraryType(named))
                {
                    foreach (var member in OperationReader.Properties(named).Select(static p => p.Type)
                        .Concat(OperationReader.Fields(named).Select(static f => f.Type)))
                    {
                        if (FindEntity(member, seen) is { } inMember)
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
