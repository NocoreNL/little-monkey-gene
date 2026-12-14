using System.Diagnostics.CodeAnalysis;

namespace LittleMonkeyGene;

/// <summary>
/// Receives a navigation at its target type and gives a result, so that work chosen at run time by the parsed request
/// can use typed queries and values without making generic methods at run time.
/// </summary>
/// <typeparam name="TParent">The entity type that declares the navigation.</typeparam>
/// <typeparam name="TResult">The type of the result.</typeparam>
internal interface IEntityNavigationVisitor<TParent, out TResult>
    where TParent : class
{
    /// <summary>
    /// Works with a navigation to a single entity.
    /// </summary>
    /// <typeparam name="TChild">The entity type the navigation leads to.</typeparam>
    /// <param name="reference">The navigation.</param>
    /// <returns>The result.</returns>
    TResult VisitReference<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(EntityReference<TParent, TChild> reference)
        where TChild : class;

    /// <summary>
    /// Works with a navigation to a collection.
    /// </summary>
    /// <typeparam name="TChild">The entity type of the collection's elements.</typeparam>
    /// <param name="collection">The navigation.</param>
    /// <returns>The result.</returns>
    TResult VisitCollection<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(EntityCollection<TParent, TChild> collection)
        where TChild : class;
}
