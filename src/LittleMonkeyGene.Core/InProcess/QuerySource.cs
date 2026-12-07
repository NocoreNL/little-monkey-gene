using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;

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
    /// Gets the operation the filters of the source's own place are collected for: <see cref="Operation.Read"/>, or
    /// <see cref="Operation.Update"/> for the collection an action is bound to. The places before it are read.
    /// </summary>
    internal Operation PlaceOperation { get; private set; } = Operation.Read;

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
    /// <param name="session">The operation's prepared guard session.</param>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>The query.</returns>
    internal abstract ValueTask<IQueryable<T>> BuildAsync(
        ApiModel model,
        OperationScope scope,
        GuardSession session,
        CancellationToken cancellationToken);

    /// <summary>
    /// Gives the ordering a query this source built carries of its own, which a read that picks rows keeps as its
    /// leading sort, breaking ties by the entity key, unless the caller orders the rows itself.
    /// </summary>
    /// <param name="built">The query <see cref="BuildAsync"/> returned.</param>
    /// <returns>The calls of the ordering, the <c>OrderBy</c> first and then each <c>ThenBy</c>; empty when it has none.</returns>
    internal virtual IReadOnlyList<MethodCallExpression> OwnOrdering(IQueryable<T> built) => [];

    /// <summary>
    /// Gives a copy of the source whose own place is filtered for another operation.
    /// </summary>
    /// <param name="operation">The operation of the place.</param>
    /// <returns>The copy, or this source when the operation is the same.</returns>
    internal QuerySource<T> AtPlace(Operation operation)
    {
        if (operation == PlaceOperation)
        {
            return this;
        }

        var copy = (QuerySource<T>)MemberwiseClone();
        copy.PlaceOperation = operation;
        return copy;
    }

    /// <summary>
    /// The entity set of <typeparamref name="T"/>, filtered at the root.
    /// </summary>
    /// <param name="nestedOnlyAllowed">
    /// Whether a nested-only set may be addressed: by the code of an operation, but not by an in-process caller.
    /// </param>
    internal sealed class Root(bool nestedOnlyAllowed) : QuerySource<T>
    {
        /// <inheritdoc/>
        internal override IReadOnlyList<NavigationHop> Path => [];

        /// <inheritdoc/>
        internal override Problem? Analyse(ApiModel model, GuardSession session)
        {
            if (model.FindEntity(typeof(T)) is not { } binding || (binding.NestedOnly && !nestedOnlyAllowed))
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
            GuardSession session,
            CancellationToken cancellationToken)
        {
            var binding = model.FindEntity(typeof(T))
                ?? throw new InvalidOperationException($"{typeof(T).Name} is not registered in the API model.");
            var filters = await binding.CollectFiltersAsync([], PlaceOperation, scope, cancellationToken).ConfigureAwait(false);
            return (IQueryable<T>)binding.ApplyFilters(binding.Query(scope.DbContext), filters);
        }
    }

    /// <summary>
    /// The query a composable function returns, run inside the read that composes it: the function's body runs as
    /// <see cref="FunctionRunner"/> runs it, on the read's scope with the invocation set, and the query it returns gets
    /// the root filters of <typeparamref name="T"/> again, collected without the invocation, so that a filter which
    /// relaxes inside the function relaxes only what the function reads, and a body that bypasses
    /// <see cref="FunctionContext.Query"/> is filtered all the same.
    /// </summary>
    internal sealed class Invoked : QuerySource<T>
    {
        private readonly OperationCall _call;
        private readonly bool _nestedOnlyAllowed;

        /// <summary>
        /// Initializes a new instance of the <see cref="Invoked"/> class.
        /// </summary>
        /// <param name="call">The composable function, its arguments and what it is bound to.</param>
        /// <param name="nestedOnlyAllowed">
        /// Whether the call may address a nested-only set it is bound to at the top level: an adapter, which refuses
        /// such paths itself, may; an in-process caller may not.
        /// </param>
        /// <exception cref="ArgumentException">
        /// The operation does not return <see cref="IQueryable{T}"/> of <typeparamref name="T"/>, or the call does not
        /// address what the operation is bound to in the way its binding needs.
        /// </exception>
        internal Invoked(OperationCall call, bool nestedOnlyAllowed)
        {
            ArgumentNullException.ThrowIfNull(call);
            var operation = call.Operation;
            if (operation.Shape != ResultShape.Query || operation.ResultEntityType != typeof(T))
            {
                throw new ArgumentException(
                    $"The operation {operation.Name} does not return IQueryable<{typeof(T).Name}>, so it cannot be composed as a query of {typeof(T).Name}.",
                    nameof(call));
            }

            call.Validate();
            _call = call;
            _nestedOnlyAllowed = nestedOnlyAllowed;
        }

        /// <inheritdoc/>
        internal override IReadOnlyList<NavigationHop> Path => [];

        /// <inheritdoc/>
        internal override Problem? Analyse(ApiModel model, GuardSession session)
        {
            if (model.FindEntity(typeof(T)) is null)
            {
                return new Problem(ProblemKind.NotFound, $"There is no entity set of {typeof(T).Name}.");
            }

            if (!_nestedOnlyAllowed && _call.RefuseTopLevelNestedOnly(model) is { } refused)
            {
                return refused;
            }

            // The operation's own authorizers run in the body's prelude, with Invoke; the session authorizes the read of T.
            session.Touch(typeof(T));
            return null;
        }

        /// <inheritdoc/>
        /// <exception cref="NotSupportedException">The read runs inside another operation.</exception>
        /// <exception cref="OperationProblemException">The body was denied, or its bound target was not found.</exception>
        internal override async ValueTask<IQueryable<T>> BuildAsync(
            ApiModel model,
            OperationScope scope,
            GuardSession session,
            CancellationToken cancellationToken)
        {
            if (scope.Invocation is not null)
            {
                throw new NotSupportedException("An operation cannot invoke another operation.");
            }

            var body = await FunctionRunner.RunBodyAsync(model, scope, _call, cancellationToken).ConfigureAwait(false);
            if (!body.IsSuccess)
            {
                throw new OperationProblemException(body.Problem!);
            }

            var returned = body.Value as IQueryable<T>
                ?? throw new InvalidOperationException($"The function {_call.Operation.Name} returned no query.");
            switch (RefusedCallFinder.Find(returned.Expression))
            {
                case nameof(EntityFrameworkQueryableExtensions.Include):
                    // Included entities would be read without their filters and their read authorization.
                    throw new InvalidOperationException(
                        $"The function {_call.Operation.Name} returns a query with Include; related entities are read through $expand or a projection, where their filters apply.");
                case nameof(EntityFrameworkQueryableExtensions.IgnoreQueryFilters):
                    // The switch would drop the host's EF Core query filters for the whole composed read, $expand included.
                    throw new InvalidOperationException(
                        $"The function {_call.Operation.Name} returns a query with IgnoreQueryFilters; the host's query filters apply to every read of the API.");
            }

            var binding = model.FindEntity(typeof(T))
                ?? throw new InvalidOperationException($"{typeof(T).Name} is not registered in the API model.");
            var filters = await binding.CollectFiltersAsync([], Operation.Read, scope with { Invocation = null }, cancellationToken)
                .ConfigureAwait(false);

            // The navigations the model auto-includes stay unloaded, as in every read of the API.
            return (IQueryable<T>)binding.ApplyFilters(
                QueryOperators.AsNoTracking(QueryOperators.IgnoreAutoIncludes(returned)),
                filters);
        }

        /// <inheritdoc/>
        /// <remarks>
        /// The query is ordered when, below the root filters and the tracking switch, it ends in an ordering, possibly
        /// under a <c>Skip</c> or <c>Take</c> over it, as in <c>OrderByDescending(p =&gt; p.Price).Take(10)</c>.
        /// </remarks>
        internal override IReadOnlyList<MethodCallExpression> OwnOrdering(IQueryable<T> built)
        {
            ArgumentNullException.ThrowIfNull(built);
            var expression = built.Expression;
            var ordering = new List<MethodCallExpression>();
            while (expression is MethodCallExpression call)
            {
                var declaring = call.Method.DeclaringType;
                if (declaring == typeof(Queryable))
                {
                    switch (call.Method.Name)
                    {
                        case nameof(Queryable.OrderBy) or nameof(Queryable.OrderByDescending):
                            ordering.Add(call);
                            ordering.Reverse();
                            return ordering;
                        case nameof(Queryable.ThenBy) or nameof(Queryable.ThenByDescending):
                            ordering.Add(call);
                            expression = call.Arguments[0];
                            continue;
                        case nameof(Queryable.Where) or nameof(Queryable.Skip) or nameof(Queryable.Take) when ordering.Count == 0:
                            expression = call.Arguments[0];
                            continue;
                        default:
                            return [];
                    }
                }

                if (ordering.Count == 0
                    && declaring == typeof(EntityFrameworkQueryableExtensions)
                    && call.Method.Name is nameof(EntityFrameworkQueryableExtensions.AsNoTracking)
                        or nameof(EntityFrameworkQueryableExtensions.AsTracking)
                        or nameof(EntityFrameworkQueryableExtensions.AsNoTrackingWithIdentityResolution)
                        or nameof(EntityFrameworkQueryableExtensions.IgnoreAutoIncludes))
                {
                    expression = call.Arguments[0];
                    continue;
                }

                return [];
            }

            return [];
        }

        /// <summary>
        /// Finds a call a composable function's query must not make, anywhere in it: <c>Include</c> or
        /// <c>ThenInclude</c>, which would read related entities past their filters, or <c>IgnoreQueryFilters</c>,
        /// which would drop the host's query filters.
        /// </summary>
        private sealed class RefusedCallFinder : ExpressionVisitor
        {
            private string? _found;

            /// <summary>
            /// Finds the first refused call in a query.
            /// </summary>
            /// <param name="expression">The query's expression.</param>
            /// <returns>
            /// <c>Include</c> for <c>Include</c> or <c>ThenInclude</c>, <c>IgnoreQueryFilters</c>, or
            /// <see langword="null"/> when the query makes no refused call.
            /// </returns>
            internal static string? Find(Expression expression)
            {
                var finder = new RefusedCallFinder();
                finder.Visit(expression);
                return finder._found;
            }

            /// <inheritdoc/>
            protected override Expression VisitMethodCall(MethodCallExpression node)
            {
                var refused = node.Method.DeclaringType != typeof(EntityFrameworkQueryableExtensions)
                    ? null
                    : node.Method.Name switch
                    {
                        nameof(EntityFrameworkQueryableExtensions.Include)
                            or nameof(EntityFrameworkQueryableExtensions.ThenInclude) => nameof(EntityFrameworkQueryableExtensions.Include),
                        nameof(EntityFrameworkQueryableExtensions.IgnoreQueryFilters) => nameof(EntityFrameworkQueryableExtensions.IgnoreQueryFilters),
                        _ => null,
                    };
                if (refused is not null)
                {
                    _found ??= refused;
                    return node;
                }

                return base.VisitMethodCall(node);
            }
        }
    }

    /// <summary>
    /// The entities reached through one navigation from a source of parents: the parents with their filters and
    /// the caller's guarded <c>Where</c>s, then the navigation, then the filters of <typeparamref name="T"/> at the
    /// navigation's place.
    /// </summary>
    /// <typeparam name="TParent">The entity type the navigation starts from.</typeparam>
    /// <param name="parent">The source of the parents; may itself be a hop.</param>
    /// <param name="parentFilters">The caller's <c>Where</c>s over the parents.</param>
    /// <param name="navigation">The registered navigation from <typeparamref name="TParent"/> to <typeparamref name="T"/>.</param>
    internal sealed class Hop<TParent>(QuerySource<TParent> parent, QueryStep<TParent>[] parentFilters, NavigationBinding navigation)
        : QuerySource<T>
        where TParent : class
    {
        private readonly NavigationHop[] _path = [.. parent.Path, new NavigationHop(navigation.ParentType, navigation.Name)];

        /// <inheritdoc/>
        internal override IReadOnlyList<NavigationHop> Path => _path;

        /// <inheritdoc/>
        internal override Problem? Analyse(ApiModel model, GuardSession session)
        {
            if (parent.Analyse(model, session) is { } missing)
            {
                return missing;
            }

            foreach (var step in parentFilters)
            {
                step.AddTo(session, parent.Path);
            }

            // The target's filters are collected by the session, once for its place, even when a lambda reaches the same place.
            session.AddOccurrence(typeof(T), _path);
            return null;
        }

        /// <inheritdoc/>
        internal override async ValueTask<IQueryable<T>> BuildAsync(
            ApiModel model,
            OperationScope scope,
            GuardSession session,
            CancellationToken cancellationToken)
        {
            var parents = await parent.BuildAsync(model, scope, session, cancellationToken).ConfigureAwait(false);
            foreach (var step in parentFilters)
            {
                parents = step.Apply(parents, session, parent.Path);
            }

            var targets = (IQueryable<T>)navigation.Navigate(parents);
            if (PlaceOperation != Operation.Read)
            {
                // The session collected the place's filters for a read; this place is filtered for its own operation.
                var binding = model.FindEntity(typeof(T))
                    ?? throw new InvalidOperationException($"{typeof(T).Name} is not registered in the API model.");
                var filters = await binding.CollectFiltersAsync(_path, PlaceOperation, scope, cancellationToken).ConfigureAwait(false);
                return (IQueryable<T>)binding.ApplyFilters(targets, filters);
            }

            // The session's binding of T combined the filters over T, so the combined filter is a predicate over T.
            return session.FiltersAt(typeof(T), _path) switch
            {
                null => targets,
                Expression<Func<T, bool>> filter => QueryOperators.Where(targets, filter),
                var other => throw new InvalidOperationException(
                    $"The filter at '{typeof(T)}' is a {other.GetType()}, not a predicate over {typeof(T)}."),
            };
        }
    }
}
