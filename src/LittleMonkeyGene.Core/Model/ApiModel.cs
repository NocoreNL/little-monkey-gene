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

    internal ApiModel(IEnumerable<EntityBinding> entities, IEnumerable<NavigationBinding> navigations)
    {
        _bySet = entities.ToDictionary(e => e.SetName, StringComparer.Ordinal);
        _byType = _bySet.Values.ToDictionary(e => e.EntityType);
        _navigations = navigations.ToDictionary(n => (n.ParentType, n.Name));
    }

    internal IReadOnlyCollection<EntityBinding> Entities => _bySet.Values;

    internal IReadOnlyCollection<NavigationBinding> Navigations => _navigations.Values;

    internal EntityBinding? FindEntity(string setName) => _bySet.GetValueOrDefault(setName);

    internal EntityBinding? FindEntity(Type entityType) => _byType.GetValueOrDefault(entityType);

    internal NavigationBinding? FindNavigation(Type parentType, string name)
        => _navigations.GetValueOrDefault((parentType, name));
}
