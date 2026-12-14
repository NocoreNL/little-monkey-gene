using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;

namespace LittleMonkeyGene;

/// <summary>
/// What the GraphQL adapter does with an entity set of entities of type <typeparamref name="T"/>, through the typed
/// access of Core's <see cref="EntitySet{T}"/> instead of reflection.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
/// <param name="set">The entity set, as the schema model holds it.</param>
internal sealed class GraphQLSetAccess<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(EntitySet<T> set) : GraphQLSetAccess
    where T : class
{
    private readonly EntitySet<T> _set = set ?? throw new ArgumentNullException(nameof(set));

    // Built on the first use of WithoutNavigations; a race builds it twice, to the same effect.
    private Func<T, T>? _copy;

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
    internal async Task<ApiResult<IReadOnlyList<object>>> ListAsync(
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

    /// <inheritdoc/>
    internal override Task<ApiResult<int>> CountAsync(IApiCaller caller, LambdaExpression? predicate, CancellationToken cancellationToken)
        => CountAsync(static c => c.Query<T>(), caller, predicate, cancellationToken);

    /// <summary>
    /// Counts as <see cref="GraphQLSetAccess.CountAsync"/> does, from the query <paramref name="root"/> starts instead
    /// of the set.
    /// </summary>
    /// <param name="root">Starts the query on the caller.</param>
    /// <param name="caller">The request's caller.</param>
    /// <param name="predicate">The predicate from <see cref="Where"/>, or <see langword="null"/> for every entity.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The number of entities, or the problem that stopped the operation.</returns>
    internal Task<ApiResult<int>> CountAsync(Func<IApiCaller, ApiQuery<T>> root, IApiCaller caller, LambdaExpression? predicate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(caller);
        return Filtered(root(caller), predicate).CountAsync(cancellationToken);
    }

    /// <inheritdoc/>
    internal override IReadOnlyList<object> WithoutNavigations(IReadOnlyList<object> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var copy = _copy ??= Copier();
        var copies = new List<object>(rows.Count);
        foreach (var row in rows)
        {
            var typed = row as T ?? throw new ArgumentException($"A row is not a {typeof(T).Name}.", nameof(rows));
            var copied = copy(typed);
            TokenTable.Copy(typed, copied);
            copies.Add(copied);
        }

        return copies;
    }

    /// <inheritdoc/>
    internal override async Task<ApiResult<object?>> FindAsync(
        IApiCaller caller,
        IReadOnlyList<(EntityProperty Property, object? Value)> key,
        EntitySelection selection,
        int? collectionLimit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(selection);

        // One equality per key property, each value a parameter.
        var predicate = KeyPredicate.Of<T>([.. key.Select(k => ((IPropertyDescriptor)k.Property, k.Value))]);
        var result = await caller.Query<T>()
            .Where(predicate)
            .Project(selection, collectionLimit)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        return result.IsSuccess ? ApiResult<object?>.Success(result.Value) : ApiResult<object?>.Failure(result.Problem!);
    }

    /// <inheritdoc/>
    internal override object CreateItem(IReadOnlyList<(EntityProperty Property, object? Value)> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var item = (_set.CreateInstance ?? throw new InvalidOperationException($"Entity set '{_set.Name}' cannot create entities."))();
        foreach (var (property, value) in values)
        {
            (property as EntityProperty<T> ?? throw new ArgumentException($"'{property.Name}' is not a property of {typeof(T).Name}.", nameof(values)))
                .Set(item, value);
        }

        return item;
    }

    /// <inheritdoc/>
    internal override async Task<ApiResult<object>> InsertAsync(IApiCaller caller, object item, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var result = await caller.InsertAsync(
            item as T ?? throw new ArgumentException($"The item is not a {typeof(T).Name}.", nameof(item)),
            cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? ApiResult<object>.Success(result.Value) : ApiResult<object>.Failure(result.Problem!);
    }

    /// <inheritdoc/>
    internal override async Task<ApiResult<object>> UpdateAsync(
        IApiCaller caller,
        IReadOnlyList<(EntityProperty Property, object? Value)> key,
        IReadOnlyList<(EntityProperty Property, object? Value)> values,
        ConcurrencyToken? expected,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(values);

        // Converted before the update starts, so that a value that does not fit is refused before anything runs.
        var changes = new List<(string Name, object? Value)>(values.Count);
        foreach (var (property, value) in values)
        {
            changes.Add((property.Name, Typed(property, nameof(values)).ClrValue(value)));
        }

        var result = await caller.UpdateAsync<T>(
            KeyOf(key),
            c =>
            {
                foreach (var (name, value) in changes)
                {
                    c.Add([name], value);
                }
            },
            expected,
            cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? ApiResult<object>.Success(result.Value.Item) : ApiResult<object>.Failure(result.Problem!);
    }

    /// <inheritdoc/>
    internal override Task<ApiResult> DeleteAsync(
        IApiCaller caller,
        IReadOnlyList<(EntityProperty Property, object? Value)> key,
        ConcurrencyToken? expected,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(key);
        return caller.DeleteAsync<T>(KeyOf(key), expected, cancellationToken);
    }

    /// <summary>
    /// Gives a key as the core takes it: each part, already of its key property's type, in key order; one value, or an
    /// array for a composite key.
    /// </summary>
    private static object KeyOf(IReadOnlyList<(EntityProperty Property, object? Value)> key)
    {
        var parts = new object[key.Count];
        for (var i = 0; i < parts.Length; i++)
        {
            var (property, value) = key[i];
            _ = Typed(property, nameof(key));
            parts[i] = value ?? throw new ArgumentException($"The key property '{property.Name}' of {typeof(T).Name} has no value.", nameof(key));
        }

        return parts.Length == 1 ? parts[0] : parts;
    }

    private static EntityProperty<T> Typed(EntityProperty property, string parameterName)
        => property as EntityProperty<T> ?? throw new ArgumentException($"'{property.Name}' is not a property of {typeof(T).Name}.", parameterName);

    private static ApiQuery<T> Filtered(ApiQuery<T> query, LambdaExpression? predicate)
        => predicate is null
            ? query
            : query.Where(predicate as Expression<Func<T, bool>>
                ?? throw new ArgumentException($"The predicate is not over {typeof(T).Name}.", nameof(predicate)));

    /// <summary>
    /// Compiles <c>row =&gt; new T { P1 = row.P1, ... }</c> over every property a projection can set, bound as
    /// projections bind them, so that a property whose setter is not public is copied too.
    /// </summary>
    private Func<T, T> Copier()
    {
        var create = _set.CreateExpression ?? throw new InvalidOperationException($"Entity set '{_set.Name}' cannot create entities.");
        var row = Expression.Parameter(typeof(T), "row");
        var bindings = new List<MemberBinding>();
        var bound = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in _set.Properties)
        {
            if (property.CanProject
                && ((MemberExpression)property.Template.Body).Member is PropertyInfo member
                && bound.Add(member.Name))
            {
                bindings.Add(Expression.Bind(member, property.Access(row)));
            }
        }

        return Expression.Lambda<Func<T, T>>(Expression.MemberInit(create, bindings), row).Compile();
    }
}
