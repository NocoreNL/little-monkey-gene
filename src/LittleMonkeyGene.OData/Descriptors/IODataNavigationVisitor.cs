using System.Diagnostics.CodeAnalysis;

namespace LittleMonkeyGene;

/// <summary>
/// Receives a navigation at its target type, so that a handler chosen at run time by the parsed path can work with
/// typed queries without making generic methods at run time.
/// </summary>
/// <typeparam name="TParent">The entity type that declares the navigation.</typeparam>
internal interface IODataNavigationVisitor<TParent>
    where TParent : class
{
    /// <summary>
    /// Works with a navigation to a single entity.
    /// </summary>
    /// <typeparam name="TChild">The entity type the navigation leads to.</typeparam>
    /// <param name="reference">The navigation.</param>
    /// <returns>A task that completes when the work is done.</returns>
    Task VisitReferenceAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(ODataReference<TParent, TChild> reference)
        where TChild : class;

    /// <summary>
    /// Works with a navigation to a collection.
    /// </summary>
    /// <typeparam name="TChild">The entity type of the collection's elements.</typeparam>
    /// <param name="collection">The navigation.</param>
    /// <returns>A task that completes when the work is done.</returns>
    Task VisitCollectionAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(ODataCollection<TParent, TChild> collection)
        where TChild : class;
}
