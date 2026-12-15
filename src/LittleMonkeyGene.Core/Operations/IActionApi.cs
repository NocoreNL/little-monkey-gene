using System.Diagnostics.CodeAnalysis;

namespace LittleMonkeyGene;

/// <summary>
/// The reads and writes of the API that an action may call, inside the action's unit of work.
/// </summary>
/// <remarks>
/// A write hands back the entity the action's context tracks, with its real values, which the action's body, its
/// later writes and every hook see. Once the unit has committed and its after-commit work is done, the properties the
/// API configuration hides get their defaults on that entity, in place, and the context stops tracking it.
/// </remarks>
public interface IActionApi : IFunctionApi
{
    /// <summary>
    /// Inserts one item into the entity set of <typeparamref name="T"/>, running the insert hooks of its entity type.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="item">The item to insert.</param>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>The inserted item; or the problem that stopped the insert.</returns>
    Task<ApiResult<T>> InsertAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(T item, CancellationToken cancellationToken = default)
        where T : class;

    /// <summary>
    /// Updates the entity of <typeparamref name="T"/> with the given key, running the update hooks of its entity type.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="key">The key value; for a composite key an <see cref="object"/> array in key order.</param>
    /// <param name="changes">Sets the properties to change.</param>
    /// <param name="expected">The concurrency token the entity was read with, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>The updated entity with its concurrency token; or the problem that stopped the update.</returns>
    Task<ApiResult<Versioned<T>>> UpdateAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        object key,
        Action<Changes<T>> changes,
        ConcurrencyToken? expected = null,
        CancellationToken cancellationToken = default)
        where T : class;

    /// <summary>
    /// Replaces the entity of <typeparamref name="T"/> that has the item's key, running the update hooks of its entity type.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="item">The item that holds the key and the new values.</param>
    /// <param name="expected">The concurrency token the entity was read with, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>The replaced entity with its concurrency token; or the problem that stopped the replace.</returns>
    Task<ApiResult<Versioned<T>>> ReplaceAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        T item,
        ConcurrencyToken? expected = null,
        CancellationToken cancellationToken = default)
        where T : class;

    /// <summary>
    /// Deletes the entity of <typeparamref name="T"/> with the given key, running the delete hooks of its entity type.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="key">The key value; for a composite key an <see cref="object"/> array in key order.</param>
    /// <param name="expected">The concurrency token the entity was read with, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>A success; or the problem that stopped the delete.</returns>
    Task<ApiResult> DeleteAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        object key,
        ConcurrencyToken? expected = null,
        CancellationToken cancellationToken = default)
        where T : class;
}
