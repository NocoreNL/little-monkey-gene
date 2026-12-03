using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// Runs protocol-neutral operations through the hooks registered in an <see cref="ApiModel"/>.
/// </summary>
/// <param name="model">The hook table.</param>
/// <param name="logger">Receives failures that must not change a response, such as a failing after-commit hook. Optional.</param>
public sealed class ApiPipeline(ApiModel model, ILogger<ApiPipeline>? logger = null)
{
    /// <summary>
    /// Reads an entity set, or the entities reached from it through one navigation. Read authorizers run for every
    /// entity type the request touches, and filters are applied at every place an entity appears.
    /// </summary>
    /// <param name="request">What to read.</param>
    /// <param name="scope">The services, database context and caller of this operation.</param>
    /// <param name="cancellationToken">Signals cancellation of the request.</param>
    /// <returns>The entities read, or the problem that stopped the read.</returns>
    public async Task<ReadResult> ReadAsync(
        ReadRequest request,
        OperationScope scope,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(scope);

        var root = model.FindEntity(request.EntitySet);
        if (root is null)
        {
            return Stopped(ProblemKind.NotFound, $"There is no entity set named '{request.EntitySet}'.");
        }

        NavigationBinding? navigation = null;
        var target = root;
        if (request.Navigation is not null)
        {
            navigation = model.FindNavigation(root.EntityType, request.Navigation);
            if (navigation is null)
            {
                return Stopped(ProblemKind.NotFound, $"'{request.EntitySet}' has no navigation named '{request.Navigation}'.");
            }

            target = model.FindEntity(navigation.ChildType)!;
        }

        // Authorization covers every entity type the request touches; one denial rejects the whole request.
        var denied = await root.AuthorizeAsync(Operation.Read, scope, cancellationToken).ConfigureAwait(false);
        if (denied is null && navigation is not null)
        {
            denied = await target.AuthorizeAsync(Operation.Read, scope, cancellationToken).ConfigureAwait(false);
        }

        if (denied is not null)
        {
            return new ReadResult(denied, []);
        }

        // Every predicate is collected before the query is built, so building it stays synchronous.
        var rootFilters = await root.CollectFiltersAsync([], Operation.Read, scope, cancellationToken).ConfigureAwait(false);
        var query = root.ApplyFilters(root.Query(scope.DbContext), rootFilters);
        if (navigation is not null)
        {
            NavigationHop[] path = [new(navigation.ParentType, navigation.Name)];
            var targetFilters = await target.CollectFiltersAsync(path, Operation.Read, scope, cancellationToken).ConfigureAwait(false);
            query = target.ApplyFilters(navigation.Navigate(query), targetFilters);
        }

        var items = await target.ToListAsync(query, cancellationToken).ConfigureAwait(false);
        return new ReadResult(null, items);
    }

    /// <summary>
    /// Inserts a new entity into an entity set, running the insert hooks of its entity type inside one transaction.
    /// </summary>
    /// <param name="entitySet">The name of the entity set.</param>
    /// <param name="item">The entity to insert.</param>
    /// <param name="scope">The services, database context and caller of this operation.</param>
    /// <param name="cancellationToken">Signals cancellation of the request.</param>
    /// <returns>The inserted entity, or the problem that stopped the insert.</returns>
    public Task<WriteResult> InsertAsync(
        string entitySet,
        object item,
        OperationScope scope,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(scope);

        var binding = model.FindEntity(entitySet);
        return binding is null
            ? Task.FromResult(new WriteResult(
                new Problem(ProblemKind.NotFound, $"There is no entity set named '{entitySet}'."),
                null))
            : binding.InsertAsync(item, scope, logger, cancellationToken);
    }

    private static ReadResult Stopped(ProblemKind kind, string message) => new(new Problem(kind, message), []);
}
