using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// The query of a composable function over an entity set, as a root list field reads it: every page and every count
/// starts from the composed root instead of the set, and gets the same <c>where</c>, ordering, cursor and projection.
/// A cursor describes only the field's <c>order</c> and the key, so a page after a cursor without <c>order</c> is
/// refused, as a bad argument, when the composed query orders its rows itself.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
/// <param name="access">The access to the entity set of the function's result type.</param>
/// <param name="root">Starts the query on a caller, such as <c>caller =&gt; ((IOperationCaller)caller).Compose&lt;T&gt;(call)</c>.</param>
/// <param name="fieldName">The name of the root field, for the refusal of a cursor.</param>
internal sealed class GraphQLComposedSet<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
    GraphQLSetAccess<T> access,
    Func<IApiCaller, ApiQuery<T>> root,
    string fieldName) : IGraphQLListSource
    where T : class
{
    /// <inheritdoc/>
    public Task<ApiResult<IReadOnlyList<object>>> ListAsync(
        IApiCaller caller,
        LambdaExpression? predicate,
        IReadOnlyList<(EntityProperty Property, bool Descending)> columns,
        int ordered,
        IReadOnlyList<object?>? after,
        EntitySelection selection,
        int take,
        int? collectionLimit,
        CancellationToken cancellationToken)
        => access.ListAsync(
            after is not null && ordered == 0
                ? c => root(c).RefuseOwnOrdering($"{fieldName} orders its results itself; give '{GraphQLArguments.Order}' to page it with '{GraphQLArguments.After}'.")
                : root,
            caller,
            predicate,
            columns,
            ordered,
            after,
            selection,
            take,
            collectionLimit,
            cancellationToken);

    /// <inheritdoc/>
    public Task<ApiResult<int>> CountAsync(IApiCaller caller, LambdaExpression? predicate, CancellationToken cancellationToken)
        => access.CountAsync(root, caller, predicate, cancellationToken);
}
