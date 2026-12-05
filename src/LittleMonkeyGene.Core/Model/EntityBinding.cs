using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// The non-generic face of an entity's hooks. The pipeline calls these members; the generic work happens in
/// <see cref="EntityBinding{T}"/>, whose type argument is fixed where the model is built.
/// </summary>
internal abstract class EntityBinding
{
    internal abstract string SetName { get; }

    internal abstract Type EntityType { get; }

    /// <summary>
    /// Gets a value indicating whether any update hook is registered for the entity.
    /// </summary>
    internal abstract bool HasUpdateHooks { get; }

    /// <summary>
    /// Gets a value indicating whether any delete hook is registered for the entity.
    /// </summary>
    internal abstract bool HasDeleteHooks { get; }

    internal abstract IEnumerable<(Type HookType, Type FilteredType, ScopeDefinition Scope)> FilterScopes { get; }

    internal abstract ValueTask<Problem?> AuthorizeAsync(Operation operation, OperationScope scope, CancellationToken cancellationToken);

    internal abstract ValueTask<object> CollectFiltersAsync(
        IReadOnlyList<NavigationHop> path,
        Operation operation,
        OperationScope scope,
        CancellationToken cancellationToken);

    internal abstract Task<WriteResult> InsertAsync(object item, OperationScope scope, ILogger? logger, CancellationToken cancellationToken);

    internal abstract IQueryable Query(DbContext dbContext);

    internal abstract IQueryable ApplyFilters(IQueryable source, object predicates);

    /// <summary>
    /// Combines the predicates collected by <see cref="CollectFiltersAsync"/> into one predicate that ANDs them all.
    /// </summary>
    /// <param name="predicates">The predicates, as returned by <see cref="CollectFiltersAsync"/>.</param>
    /// <returns>A predicate over the entity type, or <see langword="null"/> when there are no predicates.</returns>
    internal abstract LambdaExpression? CombineFilters(object predicates);
}
