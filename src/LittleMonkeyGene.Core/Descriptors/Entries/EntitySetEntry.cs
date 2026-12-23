using System.ComponentModel;

namespace LittleMonkeyGene;

/// <summary>
/// One entity set of the neutral descriptor table, seen without its entity type. The adapters turn it into their own
/// descriptors through an <see cref="IEntitySetEntryVisitor{TResult}"/>, which closes the entity type without
/// reflection.
/// </summary>
/// <remarks>
/// For code the source generator writes; not a supported API, and it can change in any release. The generator
/// ships with the library, so the code it writes always matches this version.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class EntitySetEntry
{
    /// <summary>
    /// Initializes a new instance of the <see cref="EntitySetEntry"/> class.
    /// </summary>
    /// <param name="name">The name of the entity set, as the context's property names it.</param>
    private protected EntitySetEntry(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        Name = name;
    }

    /// <summary>
    /// Gets the name of the entity set.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets the CLR type of the entities.
    /// </summary>
    public abstract Type ClrType { get; }

    /// <summary>
    /// Hands the entry to a visitor with its entity type closed.
    /// </summary>
    /// <typeparam name="TResult">The result type of the visitor.</typeparam>
    /// <param name="visitor">The visitor.</param>
    /// <returns>What the visitor returns.</returns>
    internal abstract TResult Accept<TResult>(IEntitySetEntryVisitor<TResult> visitor);
}
