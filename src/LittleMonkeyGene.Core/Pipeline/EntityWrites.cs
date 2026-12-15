using System.Diagnostics.CodeAnalysis;

namespace LittleMonkeyGene;

/// <summary>
/// The insert, update, replace and delete of the in-process API, written once for every caller: each checks its
/// arguments, builds its write operation and runs it through the <see cref="WriteRunner"/>, on the scope the host
/// gives it, and answers as the in-process API does.
/// </summary>
/// <param name="model">The hook table, which checks the items a write is given.</param>
/// <param name="host">The caller the writes run for.</param>
internal sealed class EntityWrites(ApiModel model, IWriteHost host)
{
    /// <summary>
    /// Inserts one item through the insert hooks.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="item">The item to insert.</param>
    /// <param name="cancellationToken">Signals cancellation.</param>
    /// <returns>The inserted item, or the problem that stopped the insert.</returns>
    /// <exception cref="ArgumentNullException">The item is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// The item's runtime type, or a type between it and <typeparamref name="T"/>, has an entity registration of its own.
    /// </exception>
    internal async Task<ApiResult<T>> InsertAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        T item,
        CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(item);
        model.RequireOwnType(typeof(T), item, "insert");
        var result = await host.RunWriteAsync<T>(
            (binding, scope, logger, ct) => WriteRunner.RunAsync(new InsertOperation<T>(binding, item), scope, logger, ct),
            cancellationToken).ConfigureAwait(false);
        return result.ToItem<T>();
    }

    /// <summary>
    /// Updates the entity with the given key through the update hooks: the properties the changes set get their new
    /// values, the others keep the values the database holds.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="key">The key value; for a composite key an <see cref="object"/> array in key order.</param>
    /// <param name="changes">Sets the properties to change.</param>
    /// <param name="expected">The concurrency token the entity was read with, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Signals cancellation.</param>
    /// <returns>The updated entity with its token, or the problem that stopped the update.</returns>
    /// <exception cref="ArgumentNullException">The key or the changes are <see langword="null"/>.</exception>
    internal async Task<ApiResult<Versioned<T>>> UpdateAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        object key,
        Action<Changes<T>> changes,
        ConcurrencyToken? expected,
        CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(changes);
        var list = new Changes<T>();
        changes(list);
        var result = await host.RunWriteAsync<T>(
            (binding, scope, logger, ct) => WriteRunner.RunAsync(new UpdateOperation<T>(binding, key, list.List, expected), scope, logger, ct),
            cancellationToken).ConfigureAwait(false);
        return result.ToVersioned<T>();
    }

    /// <summary>
    /// Replaces the entity that has the item's key through the update hooks.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="item">The item that holds the key and the new values.</param>
    /// <param name="expected">The concurrency token the entity was read with, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Signals cancellation.</param>
    /// <returns>The replaced entity with its token, or the problem that stopped the replace.</returns>
    /// <exception cref="ArgumentNullException">The item is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// The item's runtime type, or a type between it and <typeparamref name="T"/>, has an entity registration of its own.
    /// </exception>
    internal async Task<ApiResult<Versioned<T>>> ReplaceAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        T item,
        ConcurrencyToken? expected,
        CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(item);
        model.RequireOwnType(typeof(T), item, "replace");
        var result = await host.RunWriteAsync<T>(
            (binding, scope, logger, ct) => WriteRunner.RunAsync(new ReplaceOperation<T>(binding, item, expected), scope, logger, ct),
            cancellationToken).ConfigureAwait(false);
        return result.ToVersioned<T>();
    }

    /// <summary>
    /// Deletes the entity with the given key through the delete hooks.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="key">The key value; for a composite key an <see cref="object"/> array in key order.</param>
    /// <param name="expected">The concurrency token the entity was read with, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Signals cancellation.</param>
    /// <returns>A success, or the problem that stopped the delete.</returns>
    /// <exception cref="ArgumentNullException">The key is <see langword="null"/>.</exception>
    internal async Task<ApiResult> DeleteAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        object key,
        ConcurrencyToken? expected,
        CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(key);
        var result = await host.RunWriteAsync<T>(
            (binding, scope, logger, ct) => WriteRunner.RunAsync(new DeleteOperation<T>(binding, key, expected), scope, logger, ct),
            cancellationToken).ConfigureAwait(false);
        return result.ToDeleted();
    }
}
