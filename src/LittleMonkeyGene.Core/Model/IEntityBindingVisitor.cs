using System.Diagnostics.CodeAnalysis;

namespace LittleMonkeyGene;

/// <summary>
/// Closes the entity type of an <see cref="EntityBinding"/> without reflection.
/// </summary>
/// <typeparam name="TResult">The result type.</typeparam>
internal interface IEntityBindingVisitor<out TResult>
{
    /// <summary>
    /// Visits a binding with its entity type closed.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="binding">The binding.</param>
    /// <returns>The result.</returns>
    TResult Visit<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(EntityBinding<T> binding)
        where T : class;
}
