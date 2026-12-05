using System.Diagnostics.CodeAnalysis;

namespace LittleMonkeyGene;

/// <summary>
/// Closes the child type of a <see cref="NavigationEntry{T}"/> without reflection.
/// </summary>
/// <typeparam name="TParent">The parent entity type.</typeparam>
/// <typeparam name="TResult">The result type.</typeparam>
internal interface INavigationEntryVisitor<TParent, out TResult>
{
    /// <summary>
    /// Visits a reference navigation.
    /// </summary>
    /// <typeparam name="TChild">The referenced entity type.</typeparam>
    /// <param name="entry">The entry.</param>
    /// <returns>The result.</returns>
    TResult VisitReference<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(ReferenceEntry<TParent, TChild> entry)
        where TChild : class;

    /// <summary>
    /// Visits a collection navigation.
    /// </summary>
    /// <typeparam name="TChild">The element entity type.</typeparam>
    /// <param name="entry">The entry.</param>
    /// <returns>The result.</returns>
    TResult VisitCollection<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(CollectionEntry<TParent, TChild> entry)
        where TChild : class;
}
