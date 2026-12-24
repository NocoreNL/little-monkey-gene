using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// What the GraphQL adapter does with an entity set of entities of type <typeparamref name="T"/>, at the entity type
/// instead of through reflection: the reads of a root list field and the translation of a <c>where</c>.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
internal sealed class GraphQLSetAccess<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T> : GraphQLSetAccess
    where T : class
{
    /// <summary>
    /// Reads a page as <see cref="GraphQLSetAccess.ListAsync"/> does, from the query <paramref name="root"/> starts
    /// instead of the set: the query of a composable function.
    /// </summary>
    /// <param name="root">Starts the query on the caller.</param>
    /// <param name="caller">The request's caller.</param>
    /// <param name="predicate">The predicate from <see cref="Where"/>, or <see langword="null"/> for every entity.</param>
    /// <param name="columns">The ordering's columns, ending with the key properties, each with its direction.</param>
    /// <param name="ordered">How many of the first columns to order by; the rest are the key, which Core appends.</param>
    /// <param name="after">The values of a cursor, one per column, or <see langword="null"/> for the first page.</param>
    /// <param name="selection">What to load of each entity, keys and every column included.</param>
    /// <param name="take">The largest number of entities to read.</param>
    /// <param name="collectionLimit">The most elements the database reads of every nested collection, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The entities, or the problem that stopped the operation.</returns>
    /// <exception cref="GraphQLBadRequestException">A cursor value does not fit its column.</exception>
    internal static async Task<ApiResult<IReadOnlyList<object>>> ListAsync(
        Func<IApiCaller, ApiQuery<T>> root,
        IApiCaller caller,
        LambdaExpression? predicate,
        IReadOnlyList<(EntityProperty Property, bool Descending)> columns,
        int ordered,
        IReadOnlyList<object?>? after,
        EntitySelection selection,
        int take,
        int? collectionLimit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(selection);
        IReadOnlyList<(EntityProperty<T> Column, bool Descending)> typed =
            [.. columns.Select(c => (c.Property as EntityProperty<T> ?? throw new ArgumentException($"'{c.Property.Name}' is not a property of {typeof(T).Name}.", nameof(columns)), c.Descending))];
        var query = Filtered(root(caller), predicate);
        if (after is not null)
        {
            query = query.Where(KeysetPredicate.Build(typed, after));
        }

        for (var i = 0; i < ordered; i++)
        {
            query = typed[i].Column.Order(query, EntitySet<T>.Identity, typed[i].Descending, then: i > 0);
        }

        var result = await query
            .Take(take)
            .Project(selection, collectionLimit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return result.IsSuccess
            ? ApiResult<IReadOnlyList<object>>.Success(result.Value)
            : ApiResult<IReadOnlyList<object>>.Failure(result.Problem!);
    }

    /// <summary>
    /// Counts as <see cref="GraphQLSetAccess.CountAsync"/> does, from the query <paramref name="root"/> starts instead
    /// of the set.
    /// </summary>
    /// <param name="root">Starts the query on the caller.</param>
    /// <param name="caller">The request's caller.</param>
    /// <param name="predicate">The predicate from <see cref="Where"/>, or <see langword="null"/> for every entity.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The number of entities, or the problem that stopped the operation.</returns>
    internal static Task<ApiResult<int>> CountAsync(Func<IApiCaller, ApiQuery<T>> root, IApiCaller caller, LambdaExpression? predicate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(caller);
        return Filtered(root(caller), predicate).CountAsync(cancellationToken);
    }

    /// <inheritdoc/>
    internal override LambdaExpression Where(GraphQLSchemaModel.Entity entity, HotChocolate.Language.IValueNode where, GraphQLOptions options)
        => WhereTranslator.Translate<T>(entity, where, options);

    /// <inheritdoc/>
    internal override Task<ApiResult<IReadOnlyList<object>>> ListAsync(
        IApiCaller caller,
        LambdaExpression? predicate,
        IReadOnlyList<(EntityProperty Property, bool Descending)> columns,
        int ordered,
        IReadOnlyList<object?>? after,
        EntitySelection selection,
        int take,
        int? collectionLimit,
        CancellationToken cancellationToken)
        => ListAsync(static c => c.Query<T>(), caller, predicate, columns, ordered, after, selection, take, collectionLimit, cancellationToken);

    /// <inheritdoc/>
    internal override Task<ApiResult<int>> CountAsync(IApiCaller caller, LambdaExpression? predicate, CancellationToken cancellationToken)
        => CountAsync(static c => c.Query<T>(), caller, predicate, cancellationToken);

    private static ApiQuery<T> Filtered(ApiQuery<T> query, LambdaExpression? predicate)
        => predicate is null
            ? query
            : query.Where(predicate as Expression<Func<T, bool>>
                ?? throw new ArgumentException($"The predicate is not over {typeof(T).Name}.", nameof(predicate)));
}
