using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// An immutable description of a read: every method returns a new description, and nothing touches the database
/// until a terminal call, each of which is one operation. Filters and read authorization apply at the source and
/// inside every lambda; filters always apply before paging.
/// </summary>
/// <typeparam name="T">The entity type the query yields.</typeparam>
public sealed class ApiQuery<T>
    where T : class
{
    private readonly IApiCaller _caller;
    private readonly QuerySource<T> _source;
    private readonly QueryStep<T>[] _filters;
    private readonly QueryStep<T>[] _ordering;
    private readonly int _skip;
    private readonly int? _take;
    private readonly EntitySelection? _projection;
    private readonly int? _collectionLimit;
    private readonly string? _ownOrderingRefusal;

    internal ApiQuery(IApiCaller caller, QuerySource<T> source)
        : this(caller, source, [], [], 0, null, null)
    {
    }

    private ApiQuery(
        IApiCaller caller,
        QuerySource<T> source,
        QueryStep<T>[] filters,
        QueryStep<T>[] ordering,
        int skip,
        int? take,
        EntitySelection? projection,
        int? collectionLimit = null,
        string? ownOrderingRefusal = null)
    {
        _caller = caller;
        _source = source;
        _filters = filters;
        _ordering = ordering;
        _skip = skip;
        _take = take;
        _projection = projection;
        _collectionLimit = collectionLimit;
        _ownOrderingRefusal = ownOrderingRefusal;
    }

    /// <summary>
    /// Gets the place of the query's entities, the navigations from the root that lead to them; empty at the root.
    /// </summary>
    internal IReadOnlyList<NavigationHop> Path => _source.Path;

    private bool IsPaged => _skip > 0 || _take is not null;

    /// <summary>
    /// Restricts the query; repeated calls are combined with AND. Filters of every entity the predicate reaches
    /// through a navigation are placed inside it.
    /// </summary>
    /// <param name="predicate">The predicate.</param>
    /// <returns>A new description.</returns>
    /// <exception cref="InvalidOperationException">The query is already paged or projected.</exception>
    public ApiQuery<T> Where(Expression<Func<T, bool>> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        ThrowIfPaged(nameof(Where));
        return new(_caller, _source, [.. _filters, new QueryStep<T>.Filter(predicate)], _ordering, _skip, _take, null, null, _ownOrderingRefusal);
    }

    /// <summary>
    /// Orders the query ascending by a key, replacing any earlier ordering.
    /// </summary>
    /// <typeparam name="TKey">The type of the key.</typeparam>
    /// <param name="key">The key.</param>
    /// <returns>A new description.</returns>
    /// <exception cref="InvalidOperationException">The query is already paged or projected.</exception>
    public ApiQuery<T> OrderBy<TKey>(Expression<Func<T, TKey>> key) => Order(key, descending: false, then: false, nameof(OrderBy));

    /// <summary>
    /// Orders the query descending by a key, replacing any earlier ordering.
    /// </summary>
    /// <typeparam name="TKey">The type of the key.</typeparam>
    /// <param name="key">The key.</param>
    /// <returns>A new description.</returns>
    /// <exception cref="InvalidOperationException">The query is already paged or projected.</exception>
    public ApiQuery<T> OrderByDescending<TKey>(Expression<Func<T, TKey>> key)
        => Order(key, descending: true, then: false, nameof(OrderByDescending));

    /// <summary>
    /// Orders rows that are equal under the earlier ordering ascending by a further key.
    /// </summary>
    /// <typeparam name="TKey">The type of the key.</typeparam>
    /// <param name="key">The key.</param>
    /// <returns>A new description.</returns>
    /// <exception cref="InvalidOperationException">The query is not ordered yet, or is already paged or projected.</exception>
    public ApiQuery<T> ThenBy<TKey>(Expression<Func<T, TKey>> key) => Order(key, descending: false, then: true, nameof(ThenBy));

    /// <summary>
    /// Orders rows that are equal under the earlier ordering descending by a further key.
    /// </summary>
    /// <typeparam name="TKey">The type of the key.</typeparam>
    /// <param name="key">The key.</param>
    /// <returns>A new description.</returns>
    /// <exception cref="InvalidOperationException">The query is not ordered yet, or is already paged or projected.</exception>
    public ApiQuery<T> ThenByDescending<TKey>(Expression<Func<T, TKey>> key)
        => Order(key, descending: true, then: true, nameof(ThenByDescending));

    /// <summary>
    /// Skips a number of rows. The rows are ordered by the caller's ordering and then by the entity key, so pages are stable.
    /// </summary>
    /// <param name="count">The number of rows to skip.</param>
    /// <returns>A new description.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="count"/> is negative, or the skips of the query add up to more than <see cref="int.MaxValue"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">The query is already projected.</exception>
    public ApiQuery<T> Skip(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, int.MaxValue - _skip);
        ThrowIfProjected(nameof(Skip));

        // As in LINQ, skipping after a Take shortens what that Take left.
        return new(_caller, _source, _filters, _ordering, _skip + count, _take is { } take ? Math.Max(take - count, 0) : null, null, null, _ownOrderingRefusal);
    }

    /// <summary>
    /// Takes at most a number of rows. The rows are ordered by the caller's ordering and then by the entity key, so
    /// pages are stable.
    /// </summary>
    /// <param name="count">The largest number of rows to return.</param>
    /// <returns>A new description.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is negative.</exception>
    /// <exception cref="InvalidOperationException">The query is already projected.</exception>
    public ApiQuery<T> Take(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ThrowIfProjected(nameof(Take));
        return new(_caller, _source, _filters, _ordering, _skip, _take is { } take ? Math.Min(take, count) : count, null, null, _ownOrderingRefusal);
    }

    /// <summary>
    /// Continues the query at the related entity of a reference navigation: one row per parent that has a visible
    /// related entity, duplicates kept, never <see langword="null"/>. The filters of the related entity apply at the
    /// navigation's place, and its read authorization is part of the operation. Hops can be chained, each filtered at
    /// its own place.
    /// </summary>
    /// <typeparam name="TChild">The entity type the navigation leads to.</typeparam>
    /// <param name="navigation">A registered reference navigation read on the lambda's parameter, such as <c>o => o.Customer</c>.</param>
    /// <returns>A new description over the related entities.</returns>
    /// <exception cref="NotSupportedException">
    /// The lambda is not a registered reference navigation of <typeparamref name="T"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">The query is already ordered, paged or projected.</exception>
    public ApiQuery<TChild> Select<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(Expression<Func<T, TChild?>> navigation)
        where TChild : class
        => Hop<TChild>(navigation, collection: false, nameof(Select));

    /// <summary>
    /// Continues the query at the related entities of a collection navigation. The filters of the related entity
    /// apply at the navigation's place, and its read authorization is part of the operation. Hops can be chained, each
    /// filtered at its own place.
    /// </summary>
    /// <typeparam name="TChild">The entity type the navigation leads to.</typeparam>
    /// <param name="navigation">A registered collection navigation read on the lambda's parameter, such as <c>o => o.Lines</c>.</param>
    /// <returns>A new description over the related entities.</returns>
    /// <exception cref="NotSupportedException">
    /// The lambda is not a registered collection navigation of <typeparamref name="T"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">The query is already ordered, paged or projected.</exception>
    public ApiQuery<TChild> SelectMany<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(Expression<Func<T, IEnumerable<TChild>>> navigation)
        where TChild : class
        => Hop<TChild>(navigation, collection: true, nameof(SelectMany));

    /// <summary>
    /// Runs the query as one operation and returns the rows. The entities are not tracked.
    /// </summary>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>The rows, or the problem that stopped the operation, such as a denial or an entity type that is not exposed.</returns>
    /// <exception cref="NotSupportedException">A lambda contains an expression the API does not accept.</exception>
    /// <exception cref="InvalidOperationException">
    /// A required caller context class was not applied, a value passed with <c>With</c> has no caller context class, or
    /// the query picks rows (<c>FirstOrDefaultAsync</c>, <c>Skip</c>, <c>Take</c>) of an entity type without a primary key.
    /// </exception>
    public Task<ApiResult<IReadOnlyList<T>>> ToListAsync(CancellationToken cancellationToken = default)
        => RunShapedAsync<T, IReadOnlyList<T>>(
            first: false,
            ApplyProjection,
            static async (query, reset, ct) =>
            {
                var rows = await QueryOperators.ToListAsync(query, ct).ConfigureAwait(false);
                rows.ForEach(reset);
                return rows;
            },
            cancellationToken);

    /// <summary>
    /// Runs the query as one operation and returns its first row, ordered by the caller's ordering and then by the
    /// entity key. The entity is not tracked.
    /// </summary>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>The first row, or <see langword="null"/> when there is none; or the problem that stopped the operation.</returns>
    /// <exception cref="NotSupportedException">A lambda contains an expression the API does not accept.</exception>
    /// <exception cref="InvalidOperationException">
    /// A required caller context class was not applied, a value passed with <c>With</c> has no caller context class, or
    /// the query picks rows (<c>FirstOrDefaultAsync</c>, <c>Skip</c>, <c>Take</c>) of an entity type without a primary key.
    /// </exception>
    public Task<ApiResult<T?>> FirstOrDefaultAsync(CancellationToken cancellationToken = default)
        => RunShapedAsync<T, T?>(
            first: true,
            ApplyProjection,
            static async (query, reset, ct) =>
            {
                var row = await QueryOperators.FirstOrDefaultAsync(query, ct).ConfigureAwait(false);
                reset(row);
                return row;
            },
            cancellationToken);

    /// <summary>
    /// Runs the query as one operation and counts its rows.
    /// </summary>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>The number of rows, or the problem that stopped the operation.</returns>
    /// <exception cref="NotSupportedException">A lambda contains an expression the API does not accept.</exception>
    /// <exception cref="InvalidOperationException">
    /// A required caller context class was not applied, a value passed with <c>With</c> has no caller context class, or
    /// the query picks rows (<c>FirstOrDefaultAsync</c>, <c>Skip</c>, <c>Take</c>) of an entity type without a primary key.
    /// </exception>
    public Task<ApiResult<int>> CountAsync(CancellationToken cancellationToken = default)
        => RunAsync(first: false, QueryOperators.CountAsync, cancellationToken);

    /// <summary>
    /// Runs the query as one operation and decides whether it has any row.
    /// </summary>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>Whether there is a row, or the problem that stopped the operation.</returns>
    /// <exception cref="NotSupportedException">A lambda contains an expression the API does not accept.</exception>
    /// <exception cref="InvalidOperationException">
    /// A required caller context class was not applied, a value passed with <c>With</c> has no caller context class, or
    /// the query picks rows (<c>FirstOrDefaultAsync</c>, <c>Skip</c>, <c>Take</c>) of an entity type without a primary key.
    /// </exception>
    public Task<ApiResult<bool>> AnyAsync(CancellationToken cancellationToken = default)
        => RunAsync(first: false, QueryOperators.AnyAsync, cancellationToken);

    /// <summary>
    /// Reads each row together with its concurrency token, which a later update, replace or delete can expect. The
    /// token values are read in the database beside each row, so shadow tokens are read too. Nothing is checked here:
    /// an entity type without concurrency tokens is refused by the terminal call.
    /// </summary>
    /// <returns>A description of the same rows, each with its token.</returns>
    public VersionedQuery<T> WithConcurrencyTokens() => new(this);

    /// <summary>
    /// Shapes the rows into new entities that carry only what a selection names, with the filters of every entity
    /// the selection reaches through a navigation applied at that navigation: a collection keeps only the elements
    /// its filters accept, and a hidden or missing reference reads as <see langword="null"/>. The read authorization
    /// of every entity type reached is part of the operation. It does not change which rows the query yields, so it
    /// comes after any filters, ordering and paging, and only once.
    /// </summary>
    /// <param name="selection">The selection, of <typeparamref name="T"/>.</param>
    /// <param name="collectionLimit">
    /// The most elements to read of every collection the selection reaches, per parent: each is ordered by its
    /// element's key and taken in the database, so that it stops reading there; <see langword="null"/> reads them all.
    /// A caller that must not answer a truncated collection asks for one more than it accepts and refuses a collection
    /// that reaches the limit.
    /// </param>
    /// <returns>A new description.</returns>
    /// <exception cref="ArgumentException">The selection is not of <typeparamref name="T"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The limit is negative.</exception>
    /// <exception cref="InvalidOperationException">The query is already projected.</exception>
    internal ApiQuery<T> Project(EntitySelection selection, int? collectionLimit = null)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (collectionLimit is { } limit)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(limit, nameof(collectionLimit));
        }

        if (selection.EntityType != typeof(T))
        {
            throw new ArgumentException($"The selection is of {selection.EntityType.Name}, not of {typeof(T).Name}.", nameof(selection));
        }

        ThrowIfProjected(nameof(Project));
        return new(_caller, _source, _filters, _ordering, _skip, _take, selection, collectionLimit, _ownOrderingRefusal);
    }

    /// <summary>
    /// Runs the query as one operation, shaping its rows before the terminal call: the shape is given the rows, with
    /// every filter, ordering and page applied, and the projection, if any, still to apply.
    /// </summary>
    /// <typeparam name="TRow">The type of the shaped rows.</typeparam>
    /// <typeparam name="TResult">The type of the operation's value.</typeparam>
    /// <param name="first">Whether the terminal call picks the first row, which orders the rows by the entity key last.</param>
    /// <param name="shape">Shapes the rows, applying the projection when it is not <see langword="null"/>.</param>
    /// <param name="terminal">
    /// Runs the shaped rows, and hands every entity it returns to the reset it is given, which resets the entity's
    /// hidden properties in place before the caller gets it; a projected query's reset does nothing, since a
    /// projection carries only what its selection names, and a selection cannot name a hidden property.
    /// </param>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>The value, or the problem that stopped the operation.</returns>
    internal Task<ApiResult<TResult>> RunShapedAsync<TRow, TResult>(
        bool first,
        Func<IQueryable<T>, Expression<Func<T, T>>?, OperationScope, IQueryable<TRow>> shape,
        Func<IQueryable<TRow>, Action<T?>, CancellationToken, Task<TResult>> terminal,
        CancellationToken cancellationToken)
        => _caller.RunAsync(
            (model, session) => Analyse(model, session, first),
            async (model, scope, session, ct) =>
            {
                var (rows, projection) = await BuildAsync(model, scope, session, first, ct).ConfigureAwait(false);
                var reset = projection is null ? HiddenReset(model, scope) : NoReset;
                return await terminal(shape(rows, projection, scope), reset, ct).ConfigureAwait(false);
            },
            cancellationToken);

    /// <summary>
    /// Gives the same description on another caller, so that its terminal call runs there, such as inside an operation.
    /// </summary>
    /// <param name="caller">The caller to run on.</param>
    /// <returns>A new description.</returns>
    internal ApiQuery<T> On(IApiCaller caller)
        => new(caller, _source, _filters, _ordering, _skip, _take, _projection, _collectionLimit, _ownOrderingRefusal);

    /// <summary>
    /// Gives the same description with the filters of its own place, the last place of its path, collected for another
    /// operation, as the collection an action is bound to is filtered for <see cref="Operation.Update"/>.
    /// </summary>
    /// <param name="operation">The operation of the place.</param>
    /// <returns>A new description.</returns>
    internal ApiQuery<T> AtPlace(Operation operation)
        => new(_caller, _source.AtPlace(operation), _filters, _ordering, _skip, _take, _projection, _collectionLimit, _ownOrderingRefusal);

    /// <summary>
    /// Gives the same description, refusing to run when no caller ordering is given and the source orders its rows
    /// itself, as a composable function may: the terminal call then answers an <see cref="ProblemKind.Invalid"/>
    /// problem with <paramref name="message"/>, marked <see cref="Problem.IsBadArgument"/>. An adapter whose cursor
    /// describes only the caller's ordering and the key sets it before it pages with a cursor, since rows ordered by
    /// the source's ordering would not follow the cursor.
    /// </summary>
    /// <param name="message">The problem's message, naming what the adapter's caller asked for.</param>
    /// <returns>A new description.</returns>
    internal ApiQuery<T> RefuseOwnOrdering(string message)
    {
        ArgumentException.ThrowIfNullOrEmpty(message);
        return new(_caller, _source, _filters, _ordering, _skip, _take, _projection, _collectionLimit, message);
    }

    /// <summary>
    /// Runs the guard of the query as one operation of its caller and gives the guarded, filtered query instead of its
    /// rows, for a caller that composes it further in the same scope, such as the collection of a bound operation.
    /// </summary>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>The query, or the problem that stopped the operation.</returns>
    /// <exception cref="InvalidOperationException">The query is projected.</exception>
    internal Task<ApiResult<IQueryable<T>>> BuildQueryAsync(CancellationToken cancellationToken)
    {
        if (_projection is not null)
        {
            throw new InvalidOperationException("A projected query cannot be composed further.");
        }

        return _caller.RunAsync(
            (model, session) => Analyse(model, session, first: false),
            async (model, scope, session, ct) => (await BuildAsync(model, scope, session, first: false, ct).ConfigureAwait(false)).Rows,
            cancellationToken);
    }

    /// <summary>
    /// Orders the query by a key, picking <see cref="OrderBy{TKey}"/>, <see cref="OrderByDescending{TKey}"/>,
    /// <see cref="ThenBy{TKey}"/> or <see cref="ThenByDescending{TKey}"/>, for callers that hold the direction as data.
    /// </summary>
    /// <typeparam name="TKey">The type of the key.</typeparam>
    /// <param name="key">The key.</param>
    /// <param name="descending">Whether to order descending.</param>
    /// <param name="then">Whether to order rows equal under the earlier ordering, rather than replace it.</param>
    /// <returns>A new description.</returns>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="then"/> is set and the query is not ordered yet, or the query is already paged.
    /// </exception>
    internal ApiQuery<T> Sort<TKey>(Expression<Func<T, TKey>> key, bool descending, bool then) => (descending, then) switch
    {
        (false, false) => OrderBy(key),
        (true, false) => OrderByDescending(key),
        (false, true) => ThenBy(key),
        (true, true) => ThenByDescending(key),
    };

    private static NotSupportedException NotANavigation(LambdaExpression navigation, bool collection)
        => new($"'{navigation}' is not supported: the lambda must read one registered {(collection ? "collection" : "reference")} navigation of {typeof(T).Name} on its parameter.");

    private static IQueryable<T> ApplyProjection(IQueryable<T> rows, Expression<Func<T, T>>? projection, OperationScope scope)
        => projection is null ? rows : QueryOperators.Select(rows, projection);

    private static void NoReset(T? row)
    {
    }

    // Resets the hidden properties of a row in place, by its runtime type; a type none of whose hierarchy hides a
    // property is left alone without looking at its rows. The rows are read after every filter, so no hook sees the reset.
    private static Action<T?> HiddenReset(ApiModel model, OperationScope scope)
    {
        var db = scope.DbContext;
        var type = EntityModelIndex.For(db.Model).FindEntityType(typeof(T))
            ?? throw new InvalidOperationException($"{typeof(T).Name} is not an entity type of {db.GetType().Name}, so its hidden properties cannot be reset.");
        if (!model.HiddenValues.MayHide(type))
        {
            return NoReset;
        }

        var hidden = model.HiddenValues;
        return row =>
        {
            if (row is not null)
            {
                hidden.Reset(db, row, type);
            }
        };
    }

    private ApiQuery<TChild> Hop<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(LambdaExpression navigation, bool collection, string method)
        where TChild : class
    {
        ArgumentNullException.ThrowIfNull(navigation);
        var binding = FindNavigation(navigation, collection, typeof(TChild));
        if (_ordering.Length > 0 || IsPaged || _projection is not null)
        {
            throw new InvalidOperationException($"{method} must come before ordering, Skip, Take and Project.");
        }

        return new(_caller, new QuerySource<TChild>.Hop<T>(_source, _filters, binding));
    }

    private NavigationBinding FindNavigation(LambdaExpression navigation, bool collection, Type childType)
    {
        var body = navigation.Body;
        if (body is UnaryExpression { NodeType: ExpressionType.Convert } convert
            && !convert.Operand.Type.IsValueType && body.Type.IsAssignableFrom(convert.Operand.Type))
        {
            // A collection property typed as a list is widened to IEnumerable<TChild>.
            body = convert.Operand;
        }

        if (body is MemberExpression member && member.Expression == navigation.Parameters[0])
        {
            for (var type = typeof(T); type is not null; type = type.BaseType)
            {
                if (_caller.Model.FindNavigation(type, member.Member.Name) is { } binding)
                {
                    return binding.IsCollection == collection && binding.ChildType == childType
                        ? binding
                        : throw NotANavigation(navigation, collection);
                }
            }
        }

        throw NotANavigation(navigation, collection);
    }

    private ApiQuery<T> Order<TKey>(Expression<Func<T, TKey>> key, bool descending, bool then, string method)
    {
        ArgumentNullException.ThrowIfNull(key);
        ThrowIfPaged(method);
        if (then && _ordering.Length == 0)
        {
            throw new InvalidOperationException($"{method} must follow OrderBy or OrderByDescending.");
        }

        var step = new QueryStep<T>.Ordering<TKey>(key, descending, then);
        return new(_caller, _source, _filters, then ? [.. _ordering, step] : [step], _skip, _take, null, null, _ownOrderingRefusal);
    }

    private void ThrowIfProjected(string method)
    {
        // A projection shapes the rows; whatever picks or orders them must come before it.
        if (_projection is not null)
        {
            throw new InvalidOperationException($"{method} must come before Project, which is allowed once.");
        }
    }

    private void ThrowIfPaged(string method)
    {
        ThrowIfProjected(method);

        // Filters and ordering always apply before paging; accepting them after Skip or Take would silently change
        // what LINQ means by that order.
        if (IsPaged)
        {
            throw new InvalidOperationException($"{method} must come before Skip and Take.");
        }
    }

    // Counts and existence checks return no entity, so no reset is built for them.
    private Task<ApiResult<TResult>> RunAsync<TResult>(
        bool first,
        Func<IQueryable<T>, CancellationToken, Task<TResult>> terminal,
        CancellationToken cancellationToken)
        => _caller.RunAsync(
            (model, session) => Analyse(model, session, first),
            async (model, scope, session, ct) =>
            {
                var (rows, projection) = await BuildAsync(model, scope, session, first, ct).ConfigureAwait(false);
                return await terminal(ApplyProjection(rows, projection, scope), ct).ConfigureAwait(false);
            },
            cancellationToken);

    private Problem? Analyse(ApiModel model, GuardSession session, bool first)
    {
        if (_source.Analyse(model, session) is { } missing)
        {
            return missing;
        }

        // Checked before any hook runs: the entity key ends every ordering that picks rows.
        if ((IsPaged || first) && !session.HasPrimaryKey(typeof(T)))
        {
            throw new InvalidOperationException(
                $"{typeof(T).Name} has no primary key, so FirstOrDefaultAsync, Skip and Take cannot order its rows stably.");
        }

        foreach (var step in _filters.Concat(_ordering))
        {
            step.AddTo(session, _source.Path);
        }

        if (_projection is not null)
        {
            ProjectionBuilder.Analyse(_projection, session, _source.Path, model);
        }

        return null;
    }

    // The rows with every filter, ordering and page applied, and the projection still to apply, so that a caller can
    // read beside it what it leaves out, such as the concurrency tokens.
    private async Task<(IQueryable<T> Rows, Expression<Func<T, T>>? Projection)> BuildAsync(
        ApiModel model,
        OperationScope scope,
        GuardSession session,
        bool first,
        CancellationToken cancellationToken)
    {
        var query = await _source.BuildAsync(model, scope, session, cancellationToken).ConfigureAwait(false);

        // A caller's ordering replaces the source's own; without one, the source's ordering leads.
        var sourceOrdering = _ordering.Length == 0 ? _source.OwnOrdering(query) : [];
        if (sourceOrdering.Count > 0 && _ownOrderingRefusal is { } refusal)
        {
            throw new OperationProblemException(new Problem(ProblemKind.Invalid, refusal) { IsBadArgument = true });
        }

        foreach (var step in _filters.Concat(_ordering))
        {
            query = step.Apply(query, session, _source.Path);
        }

        if (IsPaged || first)
        {
            // The entity key ends every ordering that picks rows, so a page or a first row does not depend on the
            // database's whim.
            var keyNames = EntityModelIndex.For(scope.DbContext.Model).KeyNames(typeof(T));

            // The source's ordering sits below its root filters and the caller's Wheres, so it is repeated on top.
            var ordered = _ordering.Length > 0
                ? (IOrderedQueryable<T>)query
                : sourceOrdering.Count > 0 ? KeyOrdering.Repeat(query, sourceOrdering) : null;
            query = ordered is null ? KeyOrdering.OrderByKey(query, keyNames) : KeyOrdering.ThenByKey(ordered, keyNames);
        }

        if (_skip > 0)
        {
            query = QueryOperators.Skip(query, _skip);
        }

        if (_take is { } take)
        {
            query = QueryOperators.Take(query, take);
        }

        return (query, _projection is null ? null : ProjectionBuilder.Build<T>(_projection, session, _source.Path, model, _collectionLimit));
    }
}
