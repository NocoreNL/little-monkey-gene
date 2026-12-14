using Microsoft.EntityFrameworkCore.Metadata;
using static LittleMonkeyGene.GraphQLSchemaModel;

namespace LittleMonkeyGene;

/// <summary>
/// What GraphQL cannot expose in the exposed-model pass: sets and members without a GraphQL name, sets the projection
/// cannot build, properties without a GraphQL scalar or enum, and navigations the projection cannot assign. It also
/// keeps the enum types the properties meet, in the order met.
/// </summary>
internal sealed class GraphQLExposureRules : ExposureRules<EntityProperty, EntityNavigation>
{
    // The collection types the projection can assign a List<T> to.
    private static readonly HashSet<Type> CollectionTypes =
    [
        typeof(List<>), typeof(IList<>), typeof(ICollection<>), typeof(IEnumerable<>), typeof(IReadOnlyList<>), typeof(IReadOnlyCollection<>),
    ];

    private readonly Action<Type> _reserveTypeName;
    private readonly List<EnumModel> _enums = [];
    private readonly Dictionary<Type, (EnumModel? Type, string? Problem)> _enumsByClrType = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="GraphQLExposureRules"/> class.
    /// </summary>
    /// <param name="reserveTypeName">
    /// Reserves the GraphQL type name of a CLR type, throwing when another type already has it; called once for each
    /// enum type the schema takes.
    /// </param>
    internal GraphQLExposureRules(Action<Type> reserveTypeName) => _reserveTypeName = reserveTypeName;

    /// <inheritdoc/>
    internal override string KeyConsequence => "the entity cannot be looked up or projected";

    /// <inheritdoc/>
    internal override string MissingTarget => "which is not in the GraphQL schema";

    /// <summary>
    /// Gets the enum types the schema takes, in the order they were first met.
    /// </summary>
    internal IReadOnlyList<EnumModel> Enums => _enums;

    /// <summary>
    /// Finds the enum type of a CLR enum type that the pass met on a property, also on a property left out later (for
    /// having no setter or an invalid name).
    /// </summary>
    /// <param name="clrType">The CLR enum type, not nullable.</param>
    /// <returns>
    /// The enum type, or <see langword="null"/> if the pass met no property of the type or the type cannot be a GraphQL
    /// enum.
    /// </returns>
    internal EnumModel? EnumOf(Type clrType) => _enumsByClrType.GetValueOrDefault(clrType).Type;

    /// <inheritdoc/>
    internal override void CheckSet(IEntitySetDescriptor<EntityProperty, EntityNavigation> set)
    {
        if (!GraphQLNames.IsValid(set.Name))
        {
            throw new InvalidOperationException($"The name of entity set '{set.Name}' is not a GraphQL name.");
        }
    }

    /// <inheritdoc/>
    internal override string? RefuseSet(IEntitySetDescriptor<EntityProperty, EntityNavigation> set)
    {
        // The adapter passes only Core's entity sets to the exposed-model pass, so the cast cannot fail. A set whose
        // create expression is not a parameterless new T() has no CreateExpression, so it is left out like one without.
        return ((EntitySet)set).CreateExpression is null
            ? $"Entity type {set.ClrType.Name} has no constructor without parameters that the generated code can call, so it cannot be projected; entity set '{set.Name}' is left out."
            : null;
    }

    /// <inheritdoc/>
    internal override string? RefuseProperty(IProperty property, EntityProperty descriptor)
    {
        var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
        if (type == typeof(DateTime))
        {
            return $"has type {TypeNames.Of(property.ClrType)}, which the GraphQL schema does not support (use DateTimeOffset)";
        }

        if (type.IsEnum)
        {
            if (Enum(type).Problem is { } problem)
            {
                return $"has type {type.Name}, {problem}";
            }
        }
        else if (GraphQLScalars.Of(type) is null)
        {
            return $"has type {TypeNames.Of(property.ClrType)}, which has no GraphQL scalar";
        }

        if (!descriptor.CanProject)
        {
            return "has no setter, so it cannot be projected";
        }

        return GraphQLNames.IsValid(property.Name) ? null : "is not a GraphQL name";
    }

    /// <inheritdoc/>
    internal override string? RefuseNavigation(INavigationBase navigation, EntityNavigation descriptor)
    {
        if (navigation.IsCollection && !IsSupportedCollection(navigation.ClrType))
        {
            return $"has type {TypeNames.Of(navigation.ClrType)}, which the projection cannot build (use List<T>, IList<T>, ICollection<T>, IEnumerable<T>, IReadOnlyList<T> or IReadOnlyCollection<T>)";
        }

        if (!descriptor.CanProject)
        {
            return "has no setter, so it cannot be projected";
        }

        return GraphQLNames.IsValid(navigation.Name) ? null : "is not a GraphQL name";
    }

    /// <summary>
    /// Gives the GraphQL enum type of a CLR enum, made and its name reserved the first time it is met, or why a GraphQL
    /// enum cannot represent it: a flags enum, an enum without members, or one whose members' GraphQL names collide.
    /// </summary>
    /// <param name="clrType">The CLR enum type.</param>
    /// <returns>The enum type, or the problem that keeps it out of the schema.</returns>
    internal (EnumModel? Type, string? Problem) Enum(Type clrType)
    {
        if (_enumsByClrType.TryGetValue(clrType, out var known))
        {
            return known;
        }

        (EnumModel? Type, string? Problem) result;
        var names = System.Enum.GetNames(clrType);
        var values = names.Select(n => (Name: GraphQLNames.ToEnumValue(n), ClrName: n)).ToList();
        if (clrType.IsDefined(typeof(FlagsAttribute), inherit: false))
        {
            result = (null, "a flags enum, which a GraphQL enum cannot represent");
        }
        else if (names.Length == 0)
        {
            result = (null, "an enum without members, which a GraphQL enum cannot represent");
        }
        else if (values.DistinctBy(v => v.Name, StringComparer.Ordinal).Count() < values.Count)
        {
            result = (null, "whose members do not have distinct GraphQL names");
        }
        else
        {
            _reserveTypeName(clrType);
            var enumType = new EnumModel(clrType.Name, clrType, values);
            _enums.Add(enumType);
            result = (enumType, null);
        }

        _enumsByClrType[clrType] = result;
        return result;
    }

    private static bool IsSupportedCollection(Type clrType)
        => clrType.IsGenericType && CollectionTypes.Contains(clrType.GetGenericTypeDefinition());
}
