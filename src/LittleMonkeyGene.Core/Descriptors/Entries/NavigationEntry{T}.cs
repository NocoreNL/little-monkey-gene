using System.ComponentModel;

namespace LittleMonkeyGene;

/// <summary>
/// A navigation of an entity in the neutral descriptor table, seen without its child type.
/// </summary>
/// <typeparam name="T">The parent entity type.</typeparam>
/// <remarks>
/// For code the source generator writes; not a supported API, and it can change in any release. The generator
/// ships with the library, so the code it writes always matches this version.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class NavigationEntry<T>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="NavigationEntry{T}"/> class.
    /// </summary>
    /// <param name="name">The navigation name.</param>
    private protected NavigationEntry(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        Name = name;
    }

    /// <summary>
    /// Gets the name of the navigation, as the EF Core model names it.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Hands the entry to a visitor with its child type closed.
    /// </summary>
    /// <typeparam name="TResult">The result type of the visitor.</typeparam>
    /// <param name="visitor">The visitor.</param>
    /// <returns>What the visitor returns.</returns>
    internal abstract TResult Accept<TResult>(INavigationEntryVisitor<T, TResult> visitor);
}
