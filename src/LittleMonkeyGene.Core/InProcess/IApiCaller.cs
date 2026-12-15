using System.Diagnostics.CodeAnalysis;

namespace LittleMonkeyGene;

/// <summary>
/// What a query description needs from the caller it was started from: a way to run one operation on the caller's
/// behalf, without knowing the type of the database context.
/// </summary>
internal interface IApiCaller
{
    /// <summary>
    /// Gets the hook table, so that a query description can check its navigations when it is written.
    /// </summary>
    ApiModel Model { get; }

    /// <summary>
    /// Starts a query over the entity set of <typeparamref name="T"/>. Adapters start every query here.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <returns>The query description, which runs on this caller.</returns>
    ApiQuery<T> Query<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>()
        where T : class;

    /// <summary>
    /// Inserts one entity through the insert hooks. Adapters start every insert here.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="item">The entity to insert.</param>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>The inserted entity with its database-generated values, or the problem that stopped the insert.</returns>
    Task<ApiResult<T>> InsertAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(T item, CancellationToken cancellationToken)
        where T : class;

    /// <summary>
    /// Updates one entity through the update hooks. Adapters start every update here.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="key">The key value; for a composite key an <see cref="object"/> array in key order.</param>
    /// <param name="changes">Sets the properties to change.</param>
    /// <param name="expected">The concurrency token the entity was read with, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>The updated entity with its concurrency token, or the problem that stopped the update.</returns>
    Task<ApiResult<Versioned<T>>> UpdateAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(object key, Action<Changes<T>> changes, ConcurrencyToken? expected, CancellationToken cancellationToken)
        where T : class;

    /// <summary>
    /// Deletes one entity through the delete hooks. Adapters start every delete here.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="key">The key value; for a composite key an <see cref="object"/> array in key order.</param>
    /// <param name="expected">The concurrency token the entity was read with, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>A success, or the problem that stopped the delete.</returns>
    Task<ApiResult> DeleteAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(object key, ConcurrencyToken? expected, CancellationToken cancellationToken)
        where T : class;

    /// <summary>
    /// Runs one operation in a new scope, as described on <see cref="OperationRunner{TContext}"/>.
    /// </summary>
    /// <typeparam name="TResult">The type of the operation's value.</typeparam>
    /// <param name="analyse">
    /// Touches the operation's root and adds every lambda to the session; runs before any hook. Returns a problem,
    /// such as a missing entity set, that ends the operation.
    /// </param>
    /// <param name="execute">Builds and runs the query once the session is prepared; never called after a denial.</param>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>The value, or the problem that stopped the operation.</returns>
    Task<ApiResult<TResult>> RunAsync<TResult>(
        Func<ApiModel, GuardSession, Problem?> analyse,
        Func<ApiModel, OperationScope, GuardSession, CancellationToken, Task<TResult>> execute,
        CancellationToken cancellationToken);
}
