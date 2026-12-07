namespace LittleMonkeyGene;

/// <summary>
/// What the API configuration left out of the model: the hidden entity types and every navigation dropped with them
/// or hidden by name. Adapters use it to tell a configured omission, which they leave out silently, from something
/// the API cannot serve, which they leave out with a warning.
/// </summary>
internal sealed class ConfiguredOmissions
{
    private readonly HashSet<Type> _hiddenTypes;
    private readonly HashSet<(Type ParentType, string Name)> _hiddenNavigations;

    /// <summary>
    /// Initializes a new instance of the <see cref="ConfiguredOmissions"/> class.
    /// </summary>
    /// <param name="hiddenTypes">The entity types that are hidden.</param>
    /// <param name="hiddenNavigations">
    /// The registered navigations that were dropped, each by the type that registered it: those hidden by name and
    /// those that connect a hidden type.
    /// </param>
    internal ConfiguredOmissions(IEnumerable<Type> hiddenTypes, IEnumerable<(Type ParentType, string Name)> hiddenNavigations)
    {
        _hiddenTypes = [.. hiddenTypes];
        _hiddenNavigations = [.. hiddenNavigations];
    }

    /// <summary>
    /// Gets the omissions of a model without API configuration: none.
    /// </summary>
    internal static ConfiguredOmissions None { get; } = new([], []);

    /// <summary>
    /// Tells whether the configuration hides an entity type.
    /// </summary>
    /// <param name="type">The entity type.</param>
    /// <returns><see langword="true"/> when the type is hidden; otherwise <see langword="false"/>.</returns>
    internal bool IsHidden(Type type) => _hiddenTypes.Contains(type);

    /// <summary>
    /// Tells whether the configuration leaves a navigation out: it starts or ends at a hidden type, or it was
    /// registered, on the parent type or one of its base types (where a query looks it up), and then dropped.
    /// </summary>
    /// <param name="parentType">The entity type the navigation is declared on.</param>
    /// <param name="name">The name of the navigation.</param>
    /// <param name="targetType">The entity type the navigation leads to.</param>
    /// <returns><see langword="true"/> when the configuration leaves the navigation out; otherwise <see langword="false"/>.</returns>
    internal bool OmitsNavigation(Type parentType, string name, Type targetType)
    {
        if (IsHidden(parentType) || IsHidden(targetType))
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
}
