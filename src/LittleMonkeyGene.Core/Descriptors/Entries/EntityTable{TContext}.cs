using System.ComponentModel;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// The neutral descriptor table of one context: its entity sets with their properties and navigations. The source
/// generator emits it; each adapter builds Core's entity sets from it with its own protocol. Generic in the context so that the tables of
/// two contexts do not collide.
/// </summary>
/// <typeparam name="TContext">The database context.</typeparam>
/// <remarks>
/// For code the source generator writes; not a supported API, and it can change in any release. The generator
/// ships with the library, so the code it writes always matches this version.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class EntityTable<TContext>
    where TContext : DbContext
{
    private readonly Lazy<IReadOnlyList<EntitySetEntry>> _sets;

    /// <summary>
    /// Initializes a new instance of the <see cref="EntityTable{TContext}"/> class.
    /// </summary>
    /// <param name="sets">Builds the entries; called once, on first use.</param>
    public EntityTable(Func<IReadOnlyList<EntitySetEntry>> sets)
    {
        ArgumentNullException.ThrowIfNull(sets);
        _sets = new Lazy<IReadOnlyList<EntitySetEntry>>(sets, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>
    /// Gets the entity sets, built on first read.
    /// </summary>
    internal IReadOnlyList<EntitySetEntry> Sets => _sets.Value;
}
