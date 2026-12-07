using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace LittleMonkeyGene.Generators;

/// <summary>
/// Reads an operation class: its interface, name, binding, and the shape of its arguments and result, which the
/// operation table describes. Entity types are not known here; the emitter leaves them out of the records.
/// </summary>
internal static class OperationReader
{
    private static readonly SymbolDisplayFormat DeclaredFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    /// <summary>
    /// Reads an operation class, or returns <see langword="null"/> when the type is not one the generator can wire: not
    /// a concrete class generated code can name, not implementing exactly one operation interface, or with arguments it
    /// cannot build. The analyzers report those.
    /// </summary>
    /// <param name="type">The class.</param>
    /// <param name="compilation">The compilation, whose entity types the argument and result types are checked against.</param>
    /// <returns>The operation, or <see langword="null"/>.</returns>
    internal static OperationModel? Read(INamedTypeSymbol type, Compilation compilation)
    {
        if (type.TypeKind != TypeKind.Class || type.IsAbstract || type.IsStatic || type.IsOpenGeneric() || !type.IsAccessibleFromAssembly())
        {
            return null;
        }

        var interfaces = type.OperationInterfaces().ToList();
        if (interfaces.Count != 1)
        {
            return null;
        }

        var (kind, implemented) = interfaces[0];
        var arguments = implemented.TypeArguments;
        var bound = arguments.Length == 3 ? arguments[0] : null;
        var args = arguments[arguments.Length - 2];
        var result = arguments[arguments.Length - 1];

        var roots = new List<(INamedTypeSymbol Record, bool IsInput)>();
        var parameters = ImmutableArray<ParameterModel>.Empty;
        if (!IsNoArgs(args))
        {
            if (args is not INamedTypeSymbol argsRecord || !IsRecordCandidate(argsRecord) || !ReadMembers(argsRecord, forInput: true, out parameters))
            {
                return null;
            }

            roots.AddRange(MemberRecords(argsRecord, parameters).Select(static r => (r, true)));
        }

        var described = Describe(result);
        if (described.Record is { } resultRecord)
        {
            roots.Add((resultRecord, false));
        }

        return new OperationModel(
            type.FullName(),
            NameOf(type),
            kind,
            bound?.FullName(),
            args.FullName(),
            result.FullName(),
            described.ClrType,
            described.IsNullable,
            new EquatableArray<ParameterModel>(parameters),
            new EquatableArray<RecordModel>(Close(roots)),
            type.IsPublicEverywhere() && implemented.TypeArguments.All(static a => a.IsPublicEverywhere()),
            OperationTypeChecker.Check(type, implemented, IsFunction(kind), EntityTypes.For(compilation)).Count == 0);
    }

    /// <summary>
    /// Tells whether an operation interface is a function interface.
    /// </summary>
    internal static bool IsFunction(OperationInterface kind)
        => kind is not (OperationInterface.Action or OperationInterface.BoundAction or OperationInterface.CollectionAction);

    /// <summary>
    /// Returns the name an operation class is exposed under: <c>[OperationName]</c>'s argument, or the class name.
    /// </summary>
    internal static string NameOf(INamedTypeSymbol type)
    {
        foreach (var attribute in type.GetAttributes())
        {
            if (attribute.AttributeClass is { Name: KnownNames.OperationNameAttribute } attributeClass
                && attributeClass.ContainingNamespace.ToDisplayString() == KnownNames.Namespace
                && attribute.ConstructorArguments.Length == 1
                && attribute.ConstructorArguments[0].Value is string { Length: > 0 } name)
            {
                return name;
            }
        }

        return type.Name;
    }

    /// <summary>
    /// Tells whether a type is the core library's <c>NoArgs</c>.
    /// </summary>
    internal static bool IsNoArgs(ITypeSymbol type)
        => type is INamedTypeSymbol { Name: KnownNames.NoArgs, ContainingNamespace: { Name: KnownNames.Namespace, ContainingNamespace.IsGlobalNamespace: true } };

    /// <summary>
    /// Selects the members of a record. For an argument record, the members are what a build sets: the parameters of
    /// the widest public constructor whose parameters are all properties, then the settable properties it does not
    /// take. For a result-only record, or one generated code cannot build, they are every public readable property.
    /// </summary>
    /// <param name="record">The record type.</param>
    /// <param name="forInput">Whether an operation's arguments reach the record.</param>
    /// <param name="members">The properties, each with whether the record's constructor takes it.</param>
    /// <returns>Whether generated code can build the record.</returns>
    internal static bool SelectMembers(INamedTypeSymbol record, bool forInput, out List<(IPropertySymbol Property, bool InConstructor)> members)
    {
        var properties = Properties(record).ToList();
        var constructor = record.InstanceConstructors
            .Where(static c => c.DeclaredAccessibility == Accessibility.Public && c.Parameters.Length > 0)
            .Select(c => (Constructor: c, Properties: MatchParameters(c, properties)))
            .Where(static c => c.Properties is not null)
            .OrderByDescending(static c => c.Constructor.Parameters.Length)
            .FirstOrDefault();
        var parameterless = record.InstanceConstructors.Any(static c => c.DeclaredAccessibility == Accessibility.Public && c.Parameters.Length == 0);
        var canCreate = constructor.Properties is not null || parameterless;
        members = [];
        if (!forInput || !canCreate)
        {
            members.AddRange(properties.Select(static p => (p, false)));
            return canCreate;
        }

        var taken = new HashSet<IPropertySymbol>(SymbolEqualityComparer.Default);
        foreach (var property in constructor.Properties ?? [])
        {
            taken.Add(property);
            members.Add((property, true));
        }

        foreach (var property in properties)
        {
            if (!taken.Contains(property) && property.SetMethod is { DeclaredAccessibility: Accessibility.Public })
            {
                members.Add((property, false));
            }
        }

        return true;
    }

    /// <summary>
    /// Tells whether a type is described as a record: a concrete, non-generic class generated code can name, outside
    /// the framework's and the core library's namespaces. Entity types pass too; the emitter leaves them out.
    /// </summary>
    internal static bool IsRecordCandidate(INamedTypeSymbol type)
        => type.TypeKind == TypeKind.Class && type.SpecialType == SpecialType.None && !type.IsAbstract && !type.IsStatic
            && !type.IsOpenGeneric() && type.IsAccessibleFromAssembly() && !IsLibraryType(type);

    /// <summary>
    /// Tells whether a type belongs to the framework (a namespace under <c>System</c> or <c>Microsoft</c>) or to the
    /// library, whose public types are all in the <c>LittleMonkeyGene</c> namespace itself. A namespace below it, such
    /// as <c>LittleMonkeyGene.Samples.Shop</c>, is the user's.
    /// </summary>
    internal static bool IsLibraryType(INamedTypeSymbol type)
    {
        var root = type.ContainingNamespace;
        if (root is null || root.IsGlobalNamespace)
        {
            return false;
        }

        if (root is { Name: KnownNames.Namespace, ContainingNamespace.IsGlobalNamespace: true })
        {
            return true;
        }

        while (root is { ContainingNamespace.IsGlobalNamespace: false })
        {
            root = root.ContainingNamespace;
        }

        return root.Name is "System" or "Microsoft";
    }

    /// <summary>
    /// Lists the public instance fields of a type and its base types. Records are described by their properties only,
    /// so a field is never carried; the checker refuses one, so that it hides nothing.
    /// </summary>
    /// <param name="record">The type.</param>
    /// <returns>The fields.</returns>
    internal static IEnumerable<IFieldSymbol> Fields(INamedTypeSymbol record)
    {
        for (var current = record; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
        {
            foreach (var member in current.GetMembers())
            {
                if (member is IFieldSymbol { IsStatic: false, IsConst: false, DeclaredAccessibility: Accessibility.Public, IsImplicitlyDeclared: false } field)
                {
                    yield return field;
                }
            }
        }
    }

    /// <summary>
    /// Lists the public instance properties with a public getter, inherited ones first, each name once.
    /// </summary>
    internal static IEnumerable<IPropertySymbol> Properties(INamedTypeSymbol record)
    {
        var chain = new List<INamedTypeSymbol>();
        for (var current = record; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
        {
            chain.Insert(0, current);
        }

        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var found = new List<IPropertySymbol>();
        foreach (var type in chain)
        {
            foreach (var member in type.GetMembers())
            {
                if (member is IPropertySymbol { IsStatic: false, IsIndexer: false, DeclaredAccessibility: Accessibility.Public, GetMethod.DeclaredAccessibility: Accessibility.Public } property
                    && property.ExplicitInterfaceImplementations.IsEmpty)
                {
                    if (seen.TryGetValue(property.Name, out var index))
                    {
                        found[index] = property;
                    }
                    else
                    {
                        seen[property.Name] = found.Count;
                        found.Add(property);
                    }
                }
            }
        }

        return found;
    }

    // The records the members of a record refer to, through the properties the members were read from.
    private static IEnumerable<INamedTypeSymbol> MemberRecords(INamedTypeSymbol record, ImmutableArray<ParameterModel> members)
    {
        var names = new HashSet<string>(members.Select(static m => m.Name), StringComparer.Ordinal);
        foreach (var property in Properties(record))
        {
            if (names.Contains(property.Name) && Describe(property.Type).Record is { } nested)
            {
                yield return nested;
            }
        }
    }

    /// <summary>
    /// Adds every record the roots refer to, through their members, and returns them ordered by name. A record the
    /// arguments reach is an input; one reached only from the result is not.
    /// </summary>
    private static ImmutableArray<RecordModel> Close(List<(INamedTypeSymbol Record, bool IsInput)> roots)
    {
        var models = new Dictionary<string, RecordModel>(StringComparer.Ordinal);
        var pending = new Stack<(INamedTypeSymbol Record, bool IsRoot, bool IsInput)>(roots.Select(static r => (r.Record, true, r.IsInput)));
        while (pending.Count > 0)
        {
            var (record, isRoot, isInput) = pending.Pop();
            var name = record.FullName();
            if (models.TryGetValue(name, out var known))
            {
                if ((known.IsInput || !isInput) && (known.IsRoot || !isRoot))
                {
                    continue;
                }

                isInput |= known.IsInput;
                isRoot |= known.IsRoot;
            }

            var canCreate = ReadMembers(record, isInput, out var members);
            models[name] = new RecordModel(name, isRoot, isInput, canCreate, new EquatableArray<ParameterModel>(members));
            foreach (var nested in MemberRecords(record, members))
            {
                pending.Push((nested, false, isInput));
            }
        }

        return models.Values.OrderBy(static r => r.Type, StringComparer.Ordinal).ToImmutableArray();
    }

    /// <summary>
    /// Reads the members of a record, as <see cref="SelectMembers"/> selects them.
    /// </summary>
    /// <param name="record">The record type.</param>
    /// <param name="forInput">Whether an operation's arguments reach the record.</param>
    /// <param name="members">The members.</param>
    /// <returns>Whether generated code can build the record.</returns>
    private static bool ReadMembers(INamedTypeSymbol record, bool forInput, out ImmutableArray<ParameterModel> members)
    {
        var canCreate = SelectMembers(record, forInput, out var selected);
        members = selected.Select(static m => Member(m.Property, m.InConstructor)).ToImmutableArray();
        return canCreate;
    }

    /// <summary>
    /// Matches each constructor parameter to a property of the same type: by exact name, or else by name ignoring case
    /// when exactly one property matches so. Returns <see langword="null"/> when a parameter has no match or two
    /// parameters match one property.
    /// </summary>
    private static List<IPropertySymbol>? MatchParameters(IMethodSymbol constructor, List<IPropertySymbol> properties)
    {
        var matched = new List<IPropertySymbol>();
        foreach (var parameter in constructor.Parameters)
        {
            var exact = properties.Where(p => p.Name == parameter.Name).ToList();
            var candidates = exact.Count > 0 ? exact : properties.Where(p => string.Equals(p.Name, parameter.Name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (candidates.Count != 1
                || !SymbolEqualityComparer.Default.Equals(candidates[0].Type, parameter.Type)
                || matched.Contains(candidates[0], SymbolEqualityComparer.Default))
            {
                return null;
            }

            matched.Add(candidates[0]);
        }

        return matched;
    }

    private static ParameterModel Member(IPropertySymbol property, bool inConstructor)
    {
        var described = Describe(property.Type);
        return new ParameterModel(
            property.Name,
            described.ClrType,
            described.IsNullable,
            described.Element is not null,
            described.Record?.FullName(),
            property.Type.ToDisplayString(DeclaredFormat),
            described.Element?.ToDisplayString(DeclaredFormat),
            inConstructor);
    }

    /// <summary>
    /// Describes a parameter, member or result type: its underlying type, whether it is nullable, its element type
    /// when it is a collection, and the record that describes one value.
    /// </summary>
    private static (string ClrType, bool IsNullable, ITypeSymbol? Element, INamedTypeSymbol? Record) Describe(ITypeSymbol type)
    {
        var isNullable = type.NullableAnnotation == NullableAnnotation.Annotated && type.IsReferenceType;
        var value = Underlying(type, ref isNullable);
        var element = ElementOf(value);
        var elementNullable = false;
        var one = element is null ? value : Underlying(element, ref elementNullable);
        var record = one is INamedTypeSymbol named && IsRecordCandidate(named) ? named : null;
        return (one.WithNullableAnnotation(NullableAnnotation.None).FullName(), isNullable, element, record);
    }

    private static ITypeSymbol Underlying(ITypeSymbol type, ref bool isNullable)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
        {
            isNullable = true;
            return nullable.TypeArguments[0];
        }

        return type;
    }

    /// <summary>
    /// Returns the element type of a collection: an array other than <c>byte[]</c>, which is a scalar, or a generic type
    /// with one type argument that is or implements <c>IEnumerable&lt;T&gt;</c> of it.
    /// </summary>
    private static ITypeSymbol? ElementOf(ITypeSymbol type)
    {
        switch (type)
        {
            case IArrayTypeSymbol { Rank: 1 } array when array.ElementType.SpecialType != SpecialType.System_Byte:
                return array.ElementType;
            case INamedTypeSymbol { TypeArguments.Length: 1, SpecialType: SpecialType.None } named
                when named.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T
                    || named.AllInterfaces.Any(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T
                        && SymbolEqualityComparer.Default.Equals(i.TypeArguments[0], named.TypeArguments[0])):
                return named.TypeArguments[0];
            default:
                return null;
        }
    }
}
