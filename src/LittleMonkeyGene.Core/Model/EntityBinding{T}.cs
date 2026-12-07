using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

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

    internal OrderedHooks<IBeforeInsert<T>> BeforeInsert { get; } = new();

    internal OrderedHooks<IValidate<T>> Validators { get; } = new();

    internal OrderedHooks<IAroundInsert<T>> AroundInsert { get; } = new();

    internal OrderedHooks<IAfterInsert<T>> AfterInsert { get; } = new();

    internal OrderedHooks<IAfterInsertCommitted<T>> AfterInsertCommitted { get; } = new();

    internal OrderedHooks<IBeforeUpdate<T>> BeforeUpdate { get; } = new();

    internal OrderedHooks<IAroundUpdate<T>> AroundUpdate { get; } = new();

    internal OrderedHooks<IAfterUpdate<T>> AfterUpdate { get; } = new();

    internal OrderedHooks<IAfterUpdateCommitted<T>> AfterUpdateCommitted { get; } = new();

    internal OrderedHooks<IBeforeDelete<T>> BeforeDelete { get; } = new();

    internal OrderedHooks<IAroundDelete<T>> AroundDelete { get; } = new();

    internal OrderedHooks<IAfterDelete<T>> AfterDelete { get; } = new();

    internal OrderedHooks<IAfterDeleteCommitted<T>> AfterDeleteCommitted { get; } = new();

    internal override string SetName { get; } = setName;

    internal override bool HasUpdateHooks
        => BeforeUpdate.Count + AroundUpdate.Count + AfterUpdate.Count + AfterUpdateCommitted.Count > 0;

    internal override bool HasDeleteHooks
        => BeforeDelete.Count + AroundDelete.Count + AfterDelete.Count + AfterDeleteCommitted.Count > 0;

    internal override Type? FirstUpdateHookType
        => FirstOf(BeforeUpdate) ?? FirstOf(AroundUpdate) ?? FirstOf(AfterUpdate) ?? FirstOf(AfterUpdateCommitted);

    internal override Type? FirstDeleteHookType
        => FirstOf(BeforeDelete) ?? FirstOf(AroundDelete) ?? FirstOf(AfterDelete) ?? FirstOf(AfterDeleteCommitted);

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
            DbContext = scope.DbContext,
            EntityType = typeof(T),
            CancellationToken = cancellationToken,
            Items = scope.Items,
            Invocation = scope.Invocation,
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

        var context = NewReadContext(path, operation, scope, cancellationToken);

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

    /// <summary>
    /// Collects the predicates of the synchronous filters that apply at a place, for a caller that cannot await.
    /// </summary>
    /// <param name="path">The place; empty at the root.</param>
    /// <param name="operation">The operation the filters see.</param>
    /// <param name="scope">The services, database context and caller of the operation.</param>
    /// <returns>The predicates, for <see cref="ApplyFilters"/>.</returns>
    /// <exception cref="InvalidOperationException">An asynchronous filter applies at the place.</exception>
    internal List<Expression<Func<T, bool>>> CollectSyncFilters(
        IReadOnlyList<NavigationHop> path,
        Operation operation,
        OperationScope scope)
    {
        var applying = Filters.Where(f => f.Scope.Applies(path)).ToList();
        if (applying.Any(f => f.IsAsync))
        {
            throw new InvalidOperationException(
                $"{typeof(T).Name} has asynchronous filters; use SetAsync<{typeof(T).Name}>().");
        }

        var context = NewReadContext(path, operation, scope, CancellationToken.None);
        var predicates = new List<Expression<Func<T, bool>>>();
        foreach (var filter in applying)
        {
            // A synchronous filter's predicate is always complete: it is wrapped, never awaited.
            var predicate = filter.GetPredicate(scope.Services, context);
            predicates.Add(predicate.IsCompletedSuccessfully
                ? predicate.Result
                : throw new InvalidOperationException($"The filter {filter.HookType.Name} did not complete synchronously."));
        }

        return predicates;
    }

    internal override Task<WriteResult> InsertAsync(object item, OperationScope scope, ILogger? logger, CancellationToken cancellationToken)
    {
        if (item is not T entity)
        {
            return Task.FromResult(new WriteResult(
                new Problem(ProblemKind.Invalid, $"An item for '{SetName}' must be a {typeof(T).Name}."),
                null));
        }

        return WriteRunner.RunAsync(new InsertOperation<T>(this, entity), scope, logger, cancellationToken);
    }

    internal override Task<WriteResult> UpdateAsync(
        object key,
        IReadOnlyList<PropertyChange> changes,
        ConcurrencyToken? expected,
        OperationScope scope,
        ILogger? logger,
        CancellationToken ct)
        => WriteRunner.RunAsync(new UpdateOperation<T>(this, key, changes, expected), scope, logger, ct);

    internal override Task<WriteResult> ReplaceAsync(
        object item,
        ConcurrencyToken? expected,
        OperationScope scope,
        ILogger? logger,
        CancellationToken ct)
        => item is T entity
            ? WriteRunner.RunAsync(new ReplaceOperation<T>(this, entity, expected), scope, logger, ct)
            : Task.FromResult(new WriteResult(new Problem(ProblemKind.Invalid, $"An item for '{SetName}' must be a {typeof(T).Name}."), null));

    internal override Task<WriteResult> DeleteAsync(
        object key,
        ConcurrencyToken? expected,
        OperationScope scope,
        ILogger? logger,
        CancellationToken ct)
        => WriteRunner.RunAsync(new DeleteOperation<T>(this, key, expected), scope, logger, ct);

    /// <summary>
    /// Starts a query at the entity set without tracking: the context may already track entities this operation's
    /// filters hide, and a tracking query would fix navigations up to them; nor should a read leave entities behind.
    /// Nor does it load the navigations the model auto-includes, which would pass their targets' filters and read
    /// authorization by.
    /// </summary>
    internal override IQueryable Query(DbContext dbContext)
        => QueryOperators.AsNoTracking(QueryOperators.IgnoreAutoIncludes(dbContext.Set<T>()));

    internal override TResult Accept<TResult>(IEntityBindingVisitor<TResult> visitor) => visitor.Visit(this);

    internal override Task<IReadOnlyList<object>> RereadAsync(
        IReadOnlyList<object?> items,
        OperationScope scope,
        int cap,
        string operationName,
        bool asArray,
        CancellationToken cancellationToken)
        => EntityReread<T>.RunAsync(this, items, scope, cap, operationName, asArray, cancellationToken);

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

    internal override LambdaExpression? CombineFilters(object predicates)
    {
        var list = (List<Expression<Func<T, bool>>>)predicates;
        if (list.Count <= 1)
        {
            return list.Count == 0 ? null : list[0];
        }

        // Every predicate is kept and joined with AND over one shared parameter; none can replace another.
        var parameter = list[0].Parameters[0];
        var body = list[0].Body;
        foreach (var predicate in list.Skip(1))
        {
            body = Expression.AndAlso(body, ParameterReplacer.Inline(predicate, parameter));
        }

        return Expression.Lambda<Func<T, bool>>(body, parameter);
    }

    private static ReadContext NewReadContext(
        IReadOnlyList<NavigationHop> path,
        Operation operation,
        OperationScope scope,
        CancellationToken cancellationToken)
        => new()
        {
            User = scope.User,
            DbContext = scope.DbContext,
            EntityType = typeof(T),
            CancellationToken = cancellationToken,
            Items = scope.Items,
            Invocation = scope.Invocation,
            Path = path,
            Operation = operation,
        };

    private static Type? FirstOf<THook>(OrderedHooks<THook> hooks)
        => hooks.Entries.Select(static entry => entry.HookType).FirstOrDefault();
}
