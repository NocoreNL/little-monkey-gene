using System.Diagnostics.CodeAnalysis;

namespace LittleMonkeyGene;

/// <summary>
/// Closes the entity type of an <see cref="EntitySetEntry"/> without reflection.
/// </summary>
/// <typeparam name="TResult">The result type.</typeparam>
internal interface IEntitySetEntryVisitor<out TResult>
{
    /// <summary>
    /// Visits an entry with its entity type closed.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="entry">The entry.</param>
    /// <returns>The result.</returns>
    TResult Visit<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(EntitySetEntry<T> entry)
        where T : class;
}
