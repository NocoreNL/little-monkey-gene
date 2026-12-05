using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace LittleMonkeyGene;

/// <summary>
/// The context of a write to one entity.
/// </summary>
/// <typeparam name="T">The entity type being written.</typeparam>
public sealed class WriteContext<T> : HookContext
    where T : class
{
    /// <summary>
    /// Gets the write that is being performed.
    /// </summary>
    public required Operation Operation { get; init; }

    /// <summary>
    /// Gets the values the entity had when it was loaded, or <see langword="null"/> on an insert.
    /// </summary>
    public PropertyValues? OriginalValues { get; init; }

    /// <summary>
    /// Gets the names of the properties the write changes; members of owned types are named like <c>Address.City</c>. Empty when nothing is known to change.
    /// </summary>
    public IReadOnlySet<string> ChangedProperties { get; init; } = new HashSet<string>();
}
