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

    /// <summary>
    /// Gets the resolver of the entity's <see cref="IQuerySource{T}"/>, or <see langword="null"/> when its top-level
    /// reads start from the set.
    /// </summary>
    internal Func<IServiceProvider, IQuerySource<T>>? Source { get; private set; }

    /// <summary>
    /// Gets the class of the entity's <see cref="IQuerySource{T}"/>, for messages; <see langword="null"/> without one.
    /// </summary>
    internal Type? SourceType { get; private set; }

    internal override string SetName { get; } = setName;

    internal override bool HasUpdateHooks
        => BeforeUpdate.Count + AroundUpdate.Count + AfterUpdate.Count + AfterUpdateCommitted.Count > 0;

    internal override bool HasDeleteHooks
        => BeforeDelete.Count + AroundDelete.Count + AfterDelete.Count + AfterDeleteCommitted.Count > 0;

    internal override bool HasInsertSteps => BeforeInsert.Count + AroundInsert.Count > 0;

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

    /// <summary>
    /// Applies the filters that apply at a place to a query, each as its own <c>Where</c>: the synchronous filters
    /// first, then the asynchronous ones, awaited one at a time. The source is already built, so whatever building it
    /// ran, such as an <see cref="IQuerySource{T}"/>, ran before the filters; a caller that starts the query from its
    /// source uses <see cref="FilteredAsync(Func{IQueryable{T}}, IReadOnlyList{NavigationHop}, Operation, OperationScope, CancellationToken)"/>.
    /// </summary>
    /// <param name="source">The query to filter.</param>
    /// <param name="path">The place; empty at the root.</param>
    /// <param name="operation">The operation the filters see.</param>
    /// <param name="scope">The services, database context and caller of the operation.</param>
    /// <param name="cancellationToken">Signals cancellation; the filters see it on their context.</param>
    /// <returns>The filtered query.</returns>
    internal async ValueTask<IQueryable<T>> FilteredAsync(
        IQueryable<T> source,
        IReadOnlyList<NavigationHop> path,
        Operation operation,
        OperationScope scope,
        CancellationToken cancellationToken)
        => WhereEach(source, await PredicatesAsync(path, operation, scope, cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// Collects the filters that apply at a place, the synchronous ones first, then the asynchronous ones, awaited one
    /// at a time, and only then starts the query and applies each filter to it as its own <c>Where</c>. The filters thus
    /// run before the code that starts the query, such as an <see cref="IQuerySource{T}"/>, which sees what they left
    /// in the operation's items; and a filter that fails stops the read before that code runs.
    /// </summary>
    /// <param name="source">Starts the query to filter; called once, after the filters are collected.</param>
    /// <param name="path">The place; empty at the root.</param>
    /// <param name="operation">The operation the filters see.</param>
    /// <param name="scope">The services, database context and caller of the operation.</param>
    /// <param name="cancellationToken">Signals cancellation; the filters see it on their context.</param>
    /// <returns>The filtered query.</returns>
    internal async ValueTask<IQueryable<T>> FilteredAsync(
        Func<IQueryable<T>> source,
        IReadOnlyList<NavigationHop> path,
        Operation operation,
        OperationScope scope,
        CancellationToken cancellationToken)
    {
        var predicates = await PredicatesAsync(path, operation, scope, cancellationToken).ConfigureAwait(false);
        return WhereEach(source(), predicates);
    }

    /// <summary>
    /// Applies the synchronous filters that apply at a place to a query, each as its own <c>Where</c>, for a caller
    /// that cannot await. The source is already built, so whatever building it ran ran before the filters; a caller
    /// that starts the query from its source uses
    /// <see cref="Filtered(Func{IQueryable{T}}, IReadOnlyList{NavigationHop}, Operation, OperationScope)"/>.
    /// </summary>
    /// <param name="source">The query to filter.</param>
    /// <param name="path">The place; empty at the root.</param>
    /// <param name="operation">The operation the filters see.</param>
    /// <param name="scope">The services, database context and caller of the operation.</param>
    /// <returns>The filtered query.</returns>
    /// <exception cref="InvalidOperationException">An asynchronous filter applies at the place.</exception>
    internal IQueryable<T> Filtered(
        IQueryable<T> source,
        IReadOnlyList<NavigationHop> path,
        Operation operation,
        OperationScope scope)
        => WhereEach(source, CollectSyncFilters(path, operation, scope));

    /// <summary>
    /// Collects the synchronous filters that apply at a place, for a caller that cannot await, and only then starts the
    /// query and applies each filter to it as its own <c>Where</c>. The filters thus run before the code that starts the
    /// query, such as an <see cref="IQuerySource{T}"/>; and when an asynchronous filter applies, the read is refused
    /// before that code runs.
    /// </summary>
    /// <param name="source">Starts the query to filter; called once, after the filters are collected.</param>
    /// <param name="path">The place; empty at the root.</param>
    /// <param name="operation">The operation the filters see.</param>
    /// <param name="scope">The services, database context and caller of the operation.</param>
    /// <returns>The filtered query.</returns>
    /// <exception cref="InvalidOperationException">An asynchronous filter applies at the place.</exception>
    internal IQueryable<T> Filtered(
        Func<IQueryable<T>> source,
        IReadOnlyList<NavigationHop> path,
        Operation operation,
        OperationScope scope)
    {
        var predicates = CollectSyncFilters(path, operation, scope);
        return WhereEach(source(), predicates);
    }

    internal override async ValueTask<LambdaExpression?> CombinedFilterAsync(
        IReadOnlyList<NavigationHop> path,
        Operation operation,
        OperationScope scope,
        CancellationToken cancellationToken)
    {
        var predicates = await PredicatesAsync(path, operation, scope, cancellationToken).ConfigureAwait(false);
        if (predicates.Count <= 1)
        {
            return predicates.Count == 0 ? null : predicates[0];
        }

        // Every predicate is kept and joined with AND over one shared parameter; none can replace another.
        var parameter = predicates[0].Parameters[0];
        var body = predicates[0].Body;
        foreach (var predicate in predicates.Skip(1))
        {
            body = Expression.AndAlso(body, ParameterReplacer.Inline(predicate, parameter));
        }

        return Expression.Lambda<Func<T, bool>>(body, parameter);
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
    /// <param name="dbContext">The database context of the operation.</param>
    /// <returns>The query.</returns>
    internal IQueryable<T> Query(DbContext dbContext)
        => QueryOperators.AsNoTracking(QueryOperators.IgnoreAutoIncludes(dbContext.Set<T>()));

    /// <summary>
    /// Registers the entity's query source.
    /// </summary>
    /// <param name="hookType">The source class, for messages.</param>
    /// <param name="resolve">Resolves the source from the operation's services.</param>
    /// <exception cref="InvalidOperationException">The entity already has a query source.</exception>
    internal void SetSource(Type hookType, Func<IServiceProvider, IQuerySource<T>> resolve)
    {
        if (SourceType is { } first)
        {
            throw new InvalidOperationException(
                $"{typeof(T).Name} already has the query source {first.Name}; an entity has at most one.");
        }

        SourceType = hookType;
        Source = resolve;
    }

    /// <summary>
    /// Starts a query of the entity, untracked and without the navigations the model auto-includes, before any filter:
    /// from the entity's <see cref="IQuerySource{T}"/> for a top-level read when it has one, and otherwise from the set,
    /// as <see cref="Query"/> does. Writes, action collections, re-reads and navigations always start from the set.
    /// </summary>
    /// <param name="scope">The services, database context and caller of the operation.</param>
    /// <param name="topLevelRead">Whether the query is a top-level read, the only kind a source starts.</param>
    /// <param name="cancellationToken">Signals cancellation of the operation; the source sees it on its context.</param>
    /// <returns>The query.</returns>
    /// <exception cref="InvalidOperationException">
    /// The source returned no query, a query over another database context than the operation's, or a query that uses
    /// <c>Include</c>, <c>ThenInclude</c> or <c>IgnoreQueryFilters</c>.
    /// </exception>
    /// <remarks>
    /// The check that the query runs on the operation's context guards against mistakes, such as a source that creates
    /// a context of its own; it does not enforce a boundary. It compares query providers, so any query EF Core builds
    /// on that context passes, raw SQL included: a source is the host's own code and is trusted as such. It also
    /// refuses a query whose provider wraps EF Core's, such as one from LinqKit's <c>AsExpandable</c>, and an
    /// in-memory one.
    /// </remarks>
    internal IQueryable<T> StartQuery(OperationScope scope, bool topLevelRead, CancellationToken cancellationToken = default)
    {
        if (Source is not { } resolve || !topLevelRead)
        {
            return Query(scope.DbContext);
        }

        var hook = SourceType!.Name;
        var source = resolve(scope.Services).Source(NewReadContext([], Operation.Read, scope, cancellationToken))
            ?? throw new InvalidOperationException($"The query source {hook} of {typeof(T).Name} returned no query.");

        // A query over another context would run outside the operation's connection, transaction and caller context,
        // or fail in EF Core once a filter brings in the operation's own context; it is refused here, by name. This
        // guards against mistakes; it is no boundary, since a source is the host's own code.
        if (!ReferenceEquals(source.Provider, ((IQueryable)scope.DbContext.Set<T>()).Provider))
        {
            throw new InvalidOperationException(
                $"The query source {hook} of {typeof(T).Name} returned a query that does not run on the operation's DbContext; start it from ReadContext.DbContext.");
        }

        if (RefusedCallFinder.Find(source.Expression) is { } refused)
        {
            throw new InvalidOperationException(
                $"The query source {hook} of {typeof(T).Name} uses {refused}; related entities are read through $expand or a projection, and the host's query filters apply to every read.");
        }

        return QueryOperators.AsNoTracking(QueryOperators.IgnoreAutoIncludes(source));
    }

    internal override TResult Accept<TResult>(IEntityBindingVisitor<TResult> visitor) => visitor.Visit(this);

    internal override Task<IReadOnlyList<object>> RereadAsync(
        ApiModel model,
        IReadOnlyList<object?> items,
        OperationScope scope,
        int cap,
        string operationName,
        bool asArray,
        (EntitySelection Selection, GuardSession Session, int? CollectionLimit)? projection,
        CancellationToken cancellationToken)
        => EntityReread<T>.RunAsync(this, model, items, scope, cap, operationName, asArray, projection, cancellationToken);

    private static IQueryable<T> WhereEach(IQueryable<T> source, List<Expression<Func<T, bool>>> predicates)
    {
        var query = source;
        foreach (var predicate in predicates)
        {
            // One Where per predicate: the provider combines them with AND, and no predicate can replace another.
            query = QueryOperators.Where(query, predicate);
        }

        return query;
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

    /// <summary>
    /// Collects the predicates of the filters that apply at a place: the synchronous filters first, then the
    /// asynchronous ones, awaited one at a time.
    /// </summary>
    /// <param name="path">The place; empty at the root.</param>
    /// <param name="operation">The operation the filters see.</param>
    /// <param name="scope">The services, database context and caller of the operation.</param>
    /// <param name="cancellationToken">Signals cancellation; the filters see it on their context.</param>
    /// <returns>The predicates.</returns>
    private async ValueTask<List<Expression<Func<T, bool>>>> PredicatesAsync(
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
    /// <returns>The predicates, in registration order.</returns>
    /// <exception cref="InvalidOperationException">An asynchronous filter applies at the place.</exception>
    private List<Expression<Func<T, bool>>> CollectSyncFilters(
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
}
