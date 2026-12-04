namespace LittleMonkeyGene;

/// <summary>
/// A navigation of an entity type the OData adapter exposes.
/// </summary>
/// <typeparam name="TParent">The entity type that declares the navigation.</typeparam>
public abstract class ODataNavigation<TParent>
    where TParent : class
{
    private protected ODataNavigation(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        Name = name;
    }

    /// <summary>
    /// Gets the name of the navigation.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets the entity type the navigation leads to.
    /// </summary>
    public abstract Type TargetType { get; }

    /// <summary>
    /// Gets a value indicating whether the navigation leads to a collection rather than a single entity.
    /// </summary>
    public abstract bool IsCollection { get; }
}
