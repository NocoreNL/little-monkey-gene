using System.Diagnostics.CodeAnalysis;

namespace LittleMonkeyGene;

/// <summary>
/// Receives an entity set at its entity type, so that a handler chosen at run time by the parsed path can work with
/// typed queries without making generic methods at run time.
/// </summary>
internal interface IODataSetVisitor
{
    /// <summary>
    /// Works with the set.
    /// </summary>
    /// <typeparam name="T">The entity type of the set.</typeparam>
    /// <param name="set">The set.</param>
    /// <returns>A task that completes when the work is done.</returns>
    Task VisitAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(ODataEntitySet<T> set)
        where T : class;
}
