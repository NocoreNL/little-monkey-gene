namespace LittleMonkeyGene;

/// <summary>
/// The hook table: which entities are exposed, how they are related, and which hooks run for each of them.
/// It is filled by generated code, or by hand through <see cref="ApiModelBuilder"/>.
/// </summary>
public sealed class ApiModel
{
    private readonly Dictionary<string, EntityBinding> _bySet;
    private readonly Dictionary<Type, EntityBinding> _byType;
    private readonly Dictionary<(Type Parent, string Name), NavigationBinding> _navigations;
    private readonly Dictionary<Type, CallerContextRegistration[]> _callerContexts;

    internal ApiModel(
        IEnumerable<EntityBinding> entities,
        IEnumerable<NavigationBinding> navigations,
        IEnumerable<CallerContextRegistration> callerContexts)
    {
        _bySet = entities.ToDictionary(e => e.SetName, StringComparer.Ordinal);
        _byType = _bySet.Values.ToDictionary(e => e.EntityType);
        _navigations = navigations.ToDictionary(n => (n.ParentType, n.Name));

        // Per value type, the classes run in order of full type name, so the order does not depend on registration.
        CallerContexts = [.. callerContexts];
        _callerContexts = CallerContexts.GroupBy(c => c.ValueType).ToDictionary(
            g => g.Key,
            g => g.OrderBy(c => c.ClassType.FullName ?? c.ClassType.Name, StringComparer.Ordinal).ToArray());
    }

    internal IReadOnlyCollection<EntityBinding> Entities => _bySet.Values;

    internal IReadOnlyCollection<NavigationBinding> Navigations => _navigations.Values;

    /// <summary>
    /// Gets every caller context registration, in registration order.
    /// </summary>
    internal IReadOnlyList<CallerContextRegistration> CallerContexts { get; }

    internal EntityBinding? FindEntity(string setName) => _bySet.GetValueOrDefault(setName);

    internal EntityBinding? FindEntity(Type entityType) => _byType.GetValueOrDefault(entityType);

    /// <summary>
    /// Gets the caller context classes registered for a value type, in the order they run.
    /// </summary>
    /// <param name="valueType">The static type of a value passed by the caller.</param>
    /// <returns>The registrations, ordered by full type name of the class; empty when there are none.</returns>
    internal IReadOnlyList<CallerContextRegistration> FindCallerContexts(Type valueType)
        => _callerContexts.GetValueOrDefault(valueType) ?? [];

    internal NavigationBinding? FindNavigation(Type parentType, string name)
        => _navigations.GetValueOrDefault((parentType, name));
}
