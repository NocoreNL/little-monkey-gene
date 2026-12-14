using System.Diagnostics.CodeAnalysis;

namespace LittleMonkeyGene;

/// <summary>
/// Receives an entity set at its entity type and gives a result, so that work chosen at run time by the parsed request
/// can use typed queries and values without making generic methods at run time.
/// </summary>
/// <typeparam name="TResult">The type of the result.</typeparam>
internal interface IEntitySetVisitor<out TResult>
{
    /// <summary>
    /// Works with the set.
    /// </summary>
    /// <typeparam name="T">The entity type of the set.</typeparam>
    /// <param name="set">The set.</param>
    /// <returns>The result.</returns>
    TResult Visit<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(EntitySet<T> set)
        where T : class;
}
