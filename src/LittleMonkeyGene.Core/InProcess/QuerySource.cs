namespace LittleMonkeyGene;

/// <summary>
/// Where a query's entities come from, with the filters of their place already applied. The steps of the query
/// (<see cref="QueryStep{T}"/>) are guarded at <see cref="Path"/>.
/// </summary>
/// <typeparam name="T">The entity type the source yields.</typeparam>
internal abstract class QuerySource<T>
    where T : class
{
    /// <summary>
    /// Gets the place of the source's entities in the request, the base path of every lambda over them.
    /// </summary>
    internal abstract IReadOnlyList<NavigationHop> Path { get; }

    /// <summary>
    /// Counts the entity types the source reads as touched, so that their read authorizers run.
    /// </summary>
    /// <param name="model">The hook table.</param>
    /// <param name="session">The operation's guard session, not yet prepared.</param>
    /// <returns>A problem when the source does not exist in the model; otherwise <see langword="null"/>.</returns>
    internal abstract Problem? Analyse(ApiModel model, GuardSession session);

    /// <summary>
    /// Builds the untracked, filtered query of the source.
    /// </summary>
    /// <param name="model">The hook table.</param>
    /// <param name="scope">The services, database context and caller of the operation.</param>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>The query.</returns>
    internal abstract ValueTask<IQueryable<T>> BuildAsync(ApiModel model, OperationScope scope, CancellationToken cancellationToken);

    /// <summary>
    /// The entity set of <typeparamref name="T"/>, filtered at the root.
    /// </summary>
    internal sealed class Root : QuerySource<T>
    {
        /// <inheritdoc/>
        internal override IReadOnlyList<NavigationHop> Path => [];

        /// <inheritdoc/>
        internal override Problem? Analyse(ApiModel model, GuardSession session)
        {
            if (model.FindEntity(typeof(T)) is null)
            {
                return new Problem(ProblemKind.NotFound, $"There is no entity set of {typeof(T).Name}.");
            }

            session.Touch(typeof(T));
            return null;
        }

        /// <inheritdoc/>
        internal override async ValueTask<IQueryable<T>> BuildAsync(
            ApiModel model,
            OperationScope scope,
            CancellationToken cancellationToken)
        {
            var binding = model.FindEntity(typeof(T))
                ?? throw new InvalidOperationException($"{typeof(T).Name} is not registered in the API model.");
            var filters = await binding.CollectFiltersAsync([], Operation.Read, scope, cancellationToken).ConfigureAwait(false);
            var query = QueryOperators.AsNoTracking((IQueryable<T>)binding.Query(scope.DbContext));
            return (IQueryable<T>)binding.ApplyFilters(query, filters);
        }
    }
}
