namespace LittleMonkeyGene;

/// <summary>
/// The places in a request where a filter applies. A place is the root, or the navigation by which the entity is reached.
/// </summary>
public sealed class ScopeDefinition
{
    internal ScopeDefinition(bool isExclusion, bool root, IReadOnlyCollection<NavigationHop> hops)
    {
        IsExclusion = isExclusion;
        Root = root;
        Hops = hops;
    }

    /// <summary>
    /// Gets the scope of a filter that applies at every place.
    /// </summary>
    public static ScopeDefinition Everywhere { get; } = new(isExclusion: true, root: false, hops: []);

    /// <summary>
    /// Gets a value indicating whether the listed places are exceptions rather than the places where the filter applies.
    /// </summary>
    public bool IsExclusion { get; }

    /// <summary>
    /// Gets a value indicating whether the root is among the listed places.
    /// </summary>
    public bool Root { get; }

    /// <summary>
    /// Gets the navigations among the listed places.
    /// </summary>
    public IReadOnlyCollection<NavigationHop> Hops { get; }

    /// <summary>
    /// Reads the scope a filter class declares through <see cref="IScoped{T}"/>.
    /// </summary>
    /// <typeparam name="TFilter">The filter class.</typeparam>
    /// <typeparam name="T">The entity type the filter applies to.</typeparam>
    /// <returns>The declared scope.</returns>
    /// <exception cref="InvalidOperationException">The declared scope is empty, mixed or names something other than a property.</exception>
    public static ScopeDefinition For<TFilter, T>()
        where TFilter : IScoped<T>
        where T : class
    {
        var scope = new FilterScope<T>();
        TFilter.Scope(scope);
        return scope.Build();
    }

    /// <summary>
    /// Decides whether the filter applies to an occurrence of its entity.
    /// </summary>
    /// <param name="path">The navigations from the request root to the occurrence; empty at the root.</param>
    /// <returns><see langword="true"/> when the filter applies.</returns>
    public bool Applies(IReadOnlyList<NavigationHop> path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var listed = path.Count == 0 ? Root : IsListed(path[^1]);
        return IsExclusion ? !listed : listed;
    }

    private bool IsListed(NavigationHop place)
    {
        foreach (var hop in Hops)
        {
            if (hop.Navigation == place.Navigation && hop.ParentType.IsAssignableFrom(place.ParentType))
            {
                return true;
            }
        }

        return false;
    }
}
