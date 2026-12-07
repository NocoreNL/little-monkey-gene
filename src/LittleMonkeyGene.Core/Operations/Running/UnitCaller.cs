using System.Diagnostics.CodeAnalysis;

namespace LittleMonkeyGene;

/// <summary>
/// The caller an operation's body reads through: every query started from it runs as a step inside the operation,
/// on the operation's own scope (its services, database context, caller and invocation), with a guard session of its
/// own. It never enters the request's callers or applies caller context classes again; the operation already did.
/// </summary>
/// <param name="model">The hook table of the operation.</param>
/// <param name="scope">The scope every step runs on.</param>
/// <param name="state">The state of the operation's context; once the operation has returned, every call throws.</param>
internal sealed class UnitCaller(ApiModel model, OperationScope scope, OperationState state) : IApiCaller, IFunctionApi
{
    /// <inheritdoc/>
    ApiModel IApiCaller.Model => model;

    /// <summary>
    /// Starts a query at the entity set of <typeparamref name="T"/>, run as a step of the operation.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <returns>An empty query description.</returns>
    /// <exception cref="InvalidOperationException">The operation has returned.</exception>
    public ApiQuery<T> Query<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>()
        where T : class
    {
        state.ThrowIfReturned();
        return new(this, new QuerySource<T>.Root());
    }

    /// <inheritdoc/>
    Task<ApiResult<T>> IApiCaller.InsertAsync<T>(T item, CancellationToken cancellationToken) => throw NoWrites();

    /// <inheritdoc/>
    Task<ApiResult<Versioned<T>>> IApiCaller.UpdateAsync<T>(
        object key,
        Action<Changes<T>> changes,
        ConcurrencyToken? expected,
        CancellationToken cancellationToken)
        => throw NoWrites();

    /// <inheritdoc/>
    Task<ApiResult<Versioned<T>>> IApiCaller.ReplaceAsync<T>(T item, ConcurrencyToken? expected, CancellationToken cancellationToken)
        => throw NoWrites();

    /// <inheritdoc/>
    Task<ApiResult> IApiCaller.DeleteAsync<T>(object key, ConcurrencyToken? expected, CancellationToken cancellationToken)
        => throw NoWrites();

    /// <inheritdoc/>
    ConcurrencyToken IApiCaller.ConcurrencyTokenOf<T>(T entity)
        => ConcurrencyTokens.TokenOf(scope.DbContext.Model, entity, scope.DbContext.GetType().Name);

    /// <inheritdoc/>
    Task<ApiResult<OperationOutcome>> IApiCaller.InvokeAsync(OperationCall call, CancellationToken cancellationToken)
        => throw new NotSupportedException("An operation cannot invoke another operation.");

    /// <inheritdoc/>
    ApiQuery<T> IApiCaller.Compose<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(OperationCall call)
        => throw new NotSupportedException("An operation cannot invoke another operation.");

    /// <inheritdoc/>
    async Task<ApiResult<TResult>> IApiCaller.RunAsync<TResult>(
        Func<ApiModel, GuardSession, Problem?> analyse,
        Func<ApiModel, OperationScope, GuardSession, CancellationToken, Task<TResult>> execute,
        CancellationToken cancellationToken)
    {
        state.ThrowIfReturned();
        var session = new GuardSession(model, scope);
        if (analyse(model, session) is { } missing)
        {
            return ApiResult<TResult>.Failure(missing);
        }

        var denied = await session.PrepareAsync(cancellationToken).ConfigureAwait(false);
        return denied is not null
            ? ApiResult<TResult>.Failure(denied)
            : ApiResult<TResult>.Success(await execute(model, scope, session, cancellationToken).ConfigureAwait(false));
    }

    private static InvalidOperationException NoWrites() => new("Writes through the API are not available inside this operation.");
}
