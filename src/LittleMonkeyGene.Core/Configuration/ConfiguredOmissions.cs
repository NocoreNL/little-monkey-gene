namespace LittleMonkeyGene;

/// <summary>
/// What the API configuration left out of the model: the hidden entity types, every navigation dropped with them or
/// hidden by name, and the scalar properties hidden by name. Adapters use it to tell a configured omission, which they
/// leave out silently, from something the API cannot serve, which they leave out with a warning.
/// </summary>
internal sealed class ConfiguredOmissions
{
    private readonly HashSet<Type> _hiddenTypes;
    private readonly HashSet<(Type ParentType, string Name)> _hiddenNavigations;
    private readonly HashSet<(Type ParentType, string Name)> _namedMembers;

    /// <summary>
    /// Initializes a new instance of the <see cref="ConfiguredOmissions"/> class.
    /// </summary>
    /// <param name="hiddenTypes">The entity types that are hidden.</param>
    /// <param name="hiddenNavigations">
    /// The navigations left out: the registered ones that were dropped, each by the type that registered it (those
    /// hidden by name, on the named type and the types derived from it, and those that connect a hidden type), and
    /// those hidden by name, each by the type named, whether registered or not (such as a navigation to a type without
    /// a set); <see cref="OmitsNavigation"/> also leaves them out on every derived type. Scalar properties hidden by name
    /// may be among them, where no navigation of that name is ever looked up.
    /// </param>
    /// <param name="namedMembers">
    /// The navigations and scalar properties the configuration hides by name, as it names them.
    /// </param>
    internal ConfiguredOmissions(
        IEnumerable<Type> hiddenTypes,
        IEnumerable<(Type ParentType, string Name)> hiddenNavigations,
        IEnumerable<(Type ParentType, string Name)> namedMembers)
    {
        _hiddenTypes = [.. hiddenTypes];
        _hiddenNavigations = [.. hiddenNavigations];
        NamedMembers = [.. namedMembers];
        _namedMembers = [.. NamedMembers];
    }

    /// <summary>
    /// Gets the omissions of a model without API configuration: none.
    /// </summary>
    internal static ConfiguredOmissions None { get; } = new([], [], []);

    /// <summary>
    /// Gets the navigations and scalar properties the configuration hides by name, each by the type it names; the
    /// validator checks each of them against the EF Core model.
    /// </summary>
    internal IReadOnlyList<(Type ParentType, string Name)> NamedMembers { get; }

    /// <summary>
    /// Tells whether the configuration hides an entity type.
    /// </summary>
    /// <param name="type">The entity type.</param>
    /// <returns><see langword="true"/> when the type is hidden; otherwise <see langword="false"/>.</returns>
    internal bool IsHidden(Type type) => _hiddenTypes.Contains(type);

    /// <summary>
    /// Tells whether the configuration leaves a navigation out: it starts or ends at a hidden type or a type derived
    /// from one (hidden with its hierarchy, though it has no set to hide), or it was registered, on the parent type or
    /// one of its base types (where a query looks it up), and then dropped.
    /// </summary>
    /// <param name="parentType">The entity type the navigation is declared on.</param>
    /// <param name="name">The name of the navigation.</param>
    /// <param name="targetType">The entity type the navigation leads to.</param>
    /// <returns><see langword="true"/> when the configuration leaves the navigation out; otherwise <see langword="false"/>.</returns>
    internal bool OmitsNavigation(Type parentType, string name, Type targetType)
    {
        if (IsHiddenWithBase(parentType) || IsHiddenWithBase(targetType))
        {
            return true;
        }

        for (var type = parentType; type is not null; type = type.BaseType)
        {
            if (_hiddenNavigations.Contains((type, name)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Tells whether the configuration hides a scalar property by name, on the entity type or on one of its base
    /// types. It answers for any member named in the configuration, so the caller asks for a scalar property of the EF
    /// Core model; a navigation is answered by <see cref="OmitsNavigation"/>.
    /// </summary>
    /// <param name="entityType">The entity type the property is read on, which may be derived from the one that hides it.</param>
    /// <param name="name">The name of the property.</param>
    /// <returns><see langword="true"/> when the configuration hides the property; otherwise <see langword="false"/>.</returns>
    internal bool HidesProperty(Type entityType, string name)
    {
        if (_namedMembers.Count == 0)
        {
            return false;
        }

        for (Type? type = entityType; type is not null; type = type.BaseType)
        {
            if (_namedMembers.Contains((type, name)))
            {
                return true;
            }
        }

        return false;
    }

    // A type is hidden with its hierarchy when it or one of its base types is hidden.
    private bool IsHiddenWithBase(Type type)
    {
        for (Type? current = type; current is not null; current = current.BaseType)
        {
            if (IsHidden(current))
            {
                return true;
            }
        }

        return false;
    }
}
