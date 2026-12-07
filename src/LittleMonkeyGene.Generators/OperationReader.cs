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
    internal static OperationModel? Read(INamedTypeSymbol type)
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
            if (args is not INamedTypeSymbol argsRecord || !IsRecordCandidate(argsRecord) || !ReadMembers(argsRecord, out parameters))
            {
                return null;
            }

            roots.AddRange(MemberRecords(argsRecord, parameters).Select(static r => (r, true)));
        }

        if (Describe(result).Record is { } resultRecord)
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
            new EquatableArray<ParameterModel>(parameters),
            new EquatableArray<RecordModel>(Close(roots)),
            type.IsPublicEverywhere() && implemented.TypeArguments.All(static a => a.IsPublicEverywhere()));
    }

    private static string NameOf(INamedTypeSymbol type)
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

    private static bool IsNoArgs(ITypeSymbol type)
        => type is INamedTypeSymbol { Name: KnownNames.NoArgs, ContainingNamespace: { Name: KnownNames.Namespace, ContainingNamespace.IsGlobalNamespace: true } };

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

            var canCreate = ReadMembers(record, out var members);
            models[name] = new RecordModel(name, isRoot, isInput, canCreate, new EquatableArray<ParameterModel>(members));
            foreach (var nested in MemberRecords(record, members))
            {
                pending.Push((nested, false, isInput));
            }
        }

        return models.Values.OrderBy(static r => r.Type, StringComparer.Ordinal).ToImmutableArray();
    }

    /// <summary>
    /// Reads the members of a record. When generated code can build it, the members are what the build sets: the
    /// parameters of the widest constructor whose parameters are all properties, then the settable properties it does
    /// not take. Otherwise the members are every public readable property.
    /// </summary>
    /// <returns>Whether generated code can build the record.</returns>
    private static bool ReadMembers(INamedTypeSymbol record, out ImmutableArray<ParameterModel> members)
    {
        var properties = Properties(record).ToList();
        var byName = properties.ToDictionary(static p => p.Name, StringComparer.OrdinalIgnoreCase);
        var constructor = record.InstanceConstructors
            .Where(c => c.DeclaredAccessibility == Accessibility.Public
                && c.Parameters.Length > 0
                && c.Parameters.All(p => byName.TryGetValue(p.Name, out var property) && SymbolEqualityComparer.Default.Equals(property.Type, p.Type)))
            .OrderByDescending(static c => c.Parameters.Length)
            .FirstOrDefault();
        var parameterless = record.InstanceConstructors.Any(static c => c.DeclaredAccessibility == Accessibility.Public && c.Parameters.Length == 0);
        var builder = ImmutableArray.CreateBuilder<ParameterModel>();
        if (constructor is null && !parameterless)
        {
            builder.AddRange(properties.Select(static p => Member(p, inConstructor: false)));
            members = builder.ToImmutable();
            return false;
        }

        var taken = new HashSet<string>(StringComparer.Ordinal);
        if (constructor is not null)
        {
            foreach (var parameter in constructor.Parameters)
            {
                var property = byName[parameter.Name];
                taken.Add(property.Name);
                builder.Add(Member(property, inConstructor: true));
            }
        }

        foreach (var property in properties)
        {
            if (!taken.Contains(property.Name) && property.SetMethod is { DeclaredAccessibility: Accessibility.Public })
            {
                builder.Add(Member(property, inConstructor: false));
            }
        }

        members = builder.ToImmutable();
        return true;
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
    /// Lists the public instance properties with a public getter, inherited ones first, each name once.
    /// </summary>
    private static IEnumerable<IPropertySymbol> Properties(INamedTypeSymbol record)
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

    /// <summary>
    /// Tells whether a type is described as a record: a concrete, non-generic class generated code can name, outside
    /// the framework's and the core library's namespaces. Entity types pass too; the emitter leaves them out.
    /// </summary>
    private static bool IsRecordCandidate(INamedTypeSymbol type)
    {
        if (type.TypeKind != TypeKind.Class || type.SpecialType != SpecialType.None || type.IsAbstract || type.IsStatic
            || type.IsOpenGeneric() || !type.IsAccessibleFromAssembly())
        {
            return false;
        }

        var root = type.ContainingNamespace;
        while (root is { ContainingNamespace.IsGlobalNamespace: false })
        {
            root = root.ContainingNamespace;
        }

        return root is null || root.IsGlobalNamespace || root.Name is not ("System" or "Microsoft" or KnownNames.Namespace);
    }
}
