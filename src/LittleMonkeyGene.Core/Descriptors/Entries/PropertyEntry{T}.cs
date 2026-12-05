namespace LittleMonkeyGene;

/// <summary>
/// A property of an entity in the neutral descriptor table, seen without its value type.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
public abstract class PropertyEntry<T>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PropertyEntry{T}"/> class.
    /// </summary>
    /// <param name="name">The property name.</param>
    private protected PropertyEntry(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        Name = name;
    }

    /// <summary>
    /// Gets the name of the property, as the EF Core model names it.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Hands the entry to a visitor with its value type closed.
    /// </summary>
    /// <typeparam name="TResult">The result type of the visitor.</typeparam>
    /// <param name="visitor">The visitor.</param>
    /// <returns>What the visitor returns.</returns>
    internal abstract TResult Accept<TResult>(IPropertyEntryVisitor<T, TResult> visitor);
}
