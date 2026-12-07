using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// The query of a composable function over an entity set, as a root list field reads it: every page and every count
/// starts from the composed root instead of the set, and gets the same <c>where</c>, ordering, cursor and projection.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
/// <param name="set">The entity set of the function's result type.</param>
/// <param name="root">Starts the query on a caller, such as <c>caller =&gt; caller.Compose&lt;T&gt;(call)</c>.</param>
internal sealed class GraphQLComposedSet<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
    GraphQLEntitySet<T> set,
    Func<IApiCaller, ApiQuery<T>> root) : IGraphQLListSource
    where T : class
{
    /// <inheritdoc/>
    public Task<ApiResult<IReadOnlyList<object>>> ListAsync(
        IApiCaller caller,
        LambdaExpression? predicate,
        IReadOnlyList<(IGraphQLProperty Property, bool Descending)> columns,
        int ordered,
        IReadOnlyList<object?>? after,
        EntitySelection selection,
        int take,
        int? collectionLimit,
        CancellationToken cancellationToken)
        => set.ListAsync(root, caller, predicate, columns, ordered, after, selection, take, collectionLimit, cancellationToken);

    /// <inheritdoc/>
    public Task<ApiResult<int>> CountAsync(IApiCaller caller, LambdaExpression? predicate, CancellationToken cancellationToken)
        => set.CountAsync(root, caller, predicate, cancellationToken);
}
