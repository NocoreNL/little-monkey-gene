using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// The hooks of one entity type and the typed query operations the pipeline needs for it.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
internal sealed class EntityBinding<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(string setName) : EntityBinding
    where T : class
{
    private static readonly bool[] SyncThenAsync = [false, true];

    internal List<Func<IServiceProvider, IAuthorize<T>>> Authorizers { get; } = [];

    internal List<FilterEntry<T>> Filters { get; } = [];

    internal override string SetName { get; } = setName;

    internal override Type EntityType => typeof(T);

    internal override IEnumerable<(Type HookType, Type FilteredType, ScopeDefinition Scope)> FilterScopes
        => Filters.Select(f => (f.HookType, f.FilteredType, f.Scope));

    internal override async ValueTask<Problem?> AuthorizeAsync(
        Operation operation,
        OperationScope scope,
        CancellationToken cancellationToken)
    {
        if (Authorizers.Count == 0)
        {
            return null;
        }

        var context = new AuthorizeContext
        {
            User = scope.User,
            Services = scope.Services,
            DbContext = scope.DbContext,
            EntityType = typeof(T),
            CancellationToken = cancellationToken,
            Operation = operation,
        };
        foreach (var resolve in Authorizers)
        {
            var result = await resolve(scope.Services).Authorize(context).ConfigureAwait(false);
            if (result.IsRejected)
            {
                return result.Problem;
            }
        }

        return null;
    }

    internal override async ValueTask<object> CollectFiltersAsync(
        IReadOnlyList<NavigationHop> path,
        Operation operation,
        OperationScope scope,
        CancellationToken cancellationToken)
    {
        var predicates = new List<Expression<Func<T, bool>>>();
        if (Filters.Count == 0)
        {
            return predicates;
        }

        var context = new ReadContext
        {
            User = scope.User,
            Services = scope.Services,
            DbContext = scope.DbContext,
            EntityType = typeof(T),
            CancellationToken = cancellationToken,
            Path = path,
            Operation = operation,
        };

        // Synchronous filters first, then the asynchronous ones, awaited one at a time.
        foreach (var isAsync in SyncThenAsync)
        {
            foreach (var filter in Filters)
            {
                if (filter.IsAsync == isAsync && filter.Scope.Applies(path))
                {
                    predicates.Add(await filter.GetPredicate(scope.Services, context).ConfigureAwait(false));
                }
            }
        }

        return predicates;
    }

    internal override IQueryable Query(DbContext dbContext) => dbContext.Set<T>();

    internal override IQueryable ApplyFilters(IQueryable source, object predicates)
    {
        var query = (IQueryable<T>)source;
        foreach (var predicate in (List<Expression<Func<T, bool>>>)predicates)
        {
            // One Where per predicate: the provider combines them with AND, and no predicate can replace another.
            query = QueryOperators.Where(query, predicate);
        }

        return query;
    }

    internal override async Task<IReadOnlyList<object>> ToListAsync(IQueryable source, CancellationToken cancellationToken)
        => await QueryOperators.ToListAsync((IQueryable<T>)source, cancellationToken).ConfigureAwait(false);
}
