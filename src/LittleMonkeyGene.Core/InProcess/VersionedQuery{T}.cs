using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// A read whose rows each come with their concurrency token, made by <see cref="ApiQuery{T}.WithConcurrencyTokens"/>.
/// The token values are read in the database beside each row, shadow tokens included, so that a later update,
/// replace or delete can expect them. Nothing touches the database until a terminal call, each of which is one operation.
/// </summary>
/// <typeparam name="T">The entity type the query yields.</typeparam>
public sealed class VersionedQuery<T>
    where T : class
{
    // e => new Row(e, null), created by the compiler, so that the row's constructor is known without dynamic code;
    // Update gives it the row's item and the token reader.
    private static readonly Expression<Func<T, Row>> RowTemplate = e => new Row(e, null!);

    private readonly ApiQuery<T> _query;

    internal VersionedQuery(ApiQuery<T> query) => _query = query;

    /// <summary>
    /// Runs the query as one operation and returns the rows, each with its concurrency token. The entities are not tracked.
    /// </summary>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>The rows, or the problem that stopped the operation, such as a denial or an entity type that is not exposed.</returns>
    /// <exception cref="NotSupportedException">A lambda contains an expression the API does not accept.</exception>
    /// <exception cref="InvalidOperationException">
    /// A required caller context class was not applied, a value passed with <c>With</c> has no caller context class, or
    /// the query picks rows (<c>FirstOrDefaultAsync</c>, <c>Skip</c>, <c>Take</c>) of an entity type without a primary key.
    /// </exception>
    /// <exception cref="ArgumentException"><typeparamref name="T"/> has no concurrency tokens.</exception>
    public Task<ApiResult<IReadOnlyList<Versioned<T>>>> ToListAsync(CancellationToken cancellationToken = default)
        => _query.RunShapedAsync<Row, IReadOnlyList<Versioned<T>>>(
            first: false,
            WithTokens,
            static async (rows, reset, ct) => (await QueryOperators.ToListAsync(rows, ct).ConfigureAwait(false)).ConvertAll(r => r.ToVersioned(reset)),
            cancellationToken);

    /// <summary>
    /// Runs the query as one operation and returns its first row with its concurrency token, ordered by the caller's
    /// ordering and then by the entity key. The entity is not tracked.
    /// </summary>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>The first row, or <see langword="null"/> when there is none; or the problem that stopped the operation.</returns>
    /// <exception cref="NotSupportedException">A lambda contains an expression the API does not accept.</exception>
    /// <exception cref="InvalidOperationException">
    /// A required caller context class was not applied, a value passed with <c>With</c> has no caller context class, or
    /// the entity type has no primary key.
    /// </exception>
    /// <exception cref="ArgumentException"><typeparamref name="T"/> has no concurrency tokens.</exception>
    public Task<ApiResult<Versioned<T>?>> FirstOrDefaultAsync(CancellationToken cancellationToken = default)
        => _query.RunShapedAsync<Row, Versioned<T>?>(
            first: true,
            WithTokens,
            static async (rows, reset, ct) => (await QueryOperators.FirstOrDefaultAsync(rows, ct).ConfigureAwait(false))?.ToVersioned(reset),
            cancellationToken);

    // Pairs each row, or its projection, with its token values: the reader reads the row itself, never the projected
    // entity, which may leave the tokens out.
    private static IQueryable<Row> WithTokens(IQueryable<T> rows, Expression<Func<T, T>>? projection, OperationScope scope)
    {
        var type = EntityModelIndex.For(scope.DbContext.Model).FindEntityType(typeof(T));
        var tokens = type is null ? [] : ConcurrencyTokens.Of(type);
        if (tokens.Count == 0)
        {
            throw new ArgumentException($"{typeof(T).Name} has no concurrency token, so there is none to read.");
        }

        var reader = ConcurrencyTokens.Reader<T>(tokens);
        var entity = RowTemplate.Parameters[0];
        var construction = (NewExpression)RowTemplate.Body;
        var item = projection is null ? entity : ParameterReplacer.Inline(projection, entity);
        return QueryOperators.Select(
            rows,
            Expression.Lambda<Func<T, Row>>(construction.Update([item, ParameterReplacer.Inline(reader, entity)]), entity));
    }

    /// <summary>
    /// A row as the database gives it: the entity and the values of its concurrency tokens.
    /// </summary>
    /// <param name="Item">The entity, or its projection.</param>
    /// <param name="Tokens">The token values, in model order.</param>
    private sealed record Row(T Item, TokenValues Tokens)
    {
        /// <summary>
        /// Gives the entity with its token, its hidden properties reset in place: the token was read beside the row in
        /// the database, so the reset leaves it as it is.
        /// </summary>
        /// <param name="reset">Resets the entity's hidden properties.</param>
        /// <returns>The entity with its token.</returns>
        public Versioned<T> ToVersioned(Action<T?> reset)
        {
            reset(Item);
            return new(Item, ConcurrencyToken.From(Tokens.ToList()));
        }
    }
}
