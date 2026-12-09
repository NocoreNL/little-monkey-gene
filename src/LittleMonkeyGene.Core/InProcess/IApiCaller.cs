using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;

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
    /// Gets where failures that must not change a result are logged, such as a failing after-commit hook, if anywhere.
    /// </summary>
    ILogger? Logger { get; }

    /// <summary>
    /// Starts a query over the entity set of <typeparamref name="T"/>. Adapters start every query here.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <returns>The query description, which runs on this caller.</returns>
    ApiQuery<T> Query<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>()
        where T : class;

    /// <summary>
    /// Starts a query over the entity set of <typeparamref name="T"/> that reads again, by their keys, entities an
    /// operation returned, so that what the adapter selects of them is loaded through the guarded projection. Unlike
    /// <see cref="Query{T}"/>, it may address a nested-only set: the operation already returned its entities at the top
    /// level. The filters of <typeparamref name="T"/> and its read authorization apply as in any read, and a set that is
    /// not exposed is refused as by <see cref="Query{T}"/>. Adapters read operation results again only here.
    /// </summary>
    /// <typeparam name="T">The entity type the operation returned.</typeparam>
    /// <returns>The query description, which runs on this caller.</returns>
    ApiQuery<T> ReadAgain<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>()
        where T : class;

    /// <summary>
    /// Inserts one entity through the insert hooks. Adapters start every insert here.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="item">The entity to insert.</param>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>The inserted entity with its database-generated values, or the problem that stopped the insert.</returns>
    Task<ApiResult<T>> InsertAsync<T>(T item, CancellationToken cancellationToken)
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
    Task<ApiResult<Versioned<T>>> UpdateAsync<T>(object key, Action<Changes<T>> changes, ConcurrencyToken? expected, CancellationToken cancellationToken)
        where T : class;

    /// <summary>
    /// Replaces one entity through the update hooks. Adapters start every replace here.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="item">The item that holds the key and the new values.</param>
    /// <param name="expected">The concurrency token the entity was read with, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>The replaced entity with its concurrency token, or the problem that stopped the replace.</returns>
    Task<ApiResult<Versioned<T>>> ReplaceAsync<T>(T item, ConcurrencyToken? expected, CancellationToken cancellationToken)
        where T : class;

    /// <summary>
    /// Deletes one entity through the delete hooks. Adapters start every delete here.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="key">The key value; for a composite key an <see cref="object"/> array in key order.</param>
    /// <param name="expected">The concurrency token the entity was read with, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>A success, or the problem that stopped the delete.</returns>
    Task<ApiResult> DeleteAsync<T>(object key, ConcurrencyToken? expected, CancellationToken cancellationToken)
        where T : class;

    /// <summary>
    /// Gives the concurrency token of an entity from its own properties, without touching the database.
    /// </summary>
    /// <typeparam name="T">The entity type of the set the token is for; its concurrency tokens make the token.</typeparam>
    /// <param name="entity">The entity.</param>
    /// <returns>The token.</returns>
    ConcurrencyToken ConcurrencyTokenOf<T>(T entity)
        where T : class;

    /// <summary>
    /// Invokes a function or an action as one operation: authorized, bound, run and its result shaped, as
    /// <see cref="FunctionRunner"/> describes for a function and <see cref="ActionRunner"/> for an action. Adapters
    /// invoke every operation here.
    /// </summary>
    /// <param name="call">The operation, its arguments and what it is bound to.</param>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>The materialised result, or the problem that stopped the operation.</returns>
    Task<ApiResult<OperationOutcome>> InvokeAsync(OperationCall call, CancellationToken cancellationToken);

    /// <summary>
    /// Starts a query over the result of a composable function: the function's body runs inside the read that each
    /// terminal call starts, and its query gets the root filters of <typeparamref name="T"/> again, collected without
    /// the invocation. Adapters compose every composable function here.
    /// </summary>
    /// <typeparam name="T">The entity type the function's query yields.</typeparam>
    /// <param name="call">The composable function, its arguments and what it is bound to.</param>
    /// <returns>The query description, which runs on this caller.</returns>
    /// <exception cref="ArgumentException">
    /// The operation does not return <see cref="IQueryable{T}"/> of <typeparamref name="T"/>.
    /// </exception>
    ApiQuery<T> Compose<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(OperationCall call)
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
