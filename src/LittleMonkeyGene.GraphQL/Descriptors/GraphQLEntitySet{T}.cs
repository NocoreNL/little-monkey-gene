using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// An entity set of entities of type <typeparamref name="T"/>, with the typed access the GraphQL adapter uses
/// instead of reflection.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
internal sealed class GraphQLEntitySet<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T> : GraphQLEntitySet
    where T : class
{
    // Keys per query when entities are read again: a composite key spends one parameter per part, so a chunk stays
    // well under SQL Server's 2 100.
    private const int ReadAgainChunkSize = 100;

    private readonly Dictionary<string, GraphQLProperty<T>> _properties;
    private readonly Dictionary<string, GraphQLNavigation<T>> _navigations;

    /// <summary>
    /// Initializes a new instance of the <see cref="GraphQLEntitySet{T}"/> class.
    /// </summary>
    /// <param name="name">The name of the entity set, from which the GraphQL list field is named.</param>
    /// <param name="create">
    /// The call of the parameterless constructor as an expression, <c>() =&gt; new T()</c>, from which projections
    /// build entities; <see langword="null"/> if the entity type has no constructor the generated code can call,
    /// which leaves the entity type out of the GraphQL schema with a warning, because it cannot be projected.
    /// </param>
    /// <param name="createInstance">
    /// Creates a new, empty entity, for inserts; <see langword="null"/> if the entity type has no constructor the
    /// generated code can call.
    /// </param>
    /// <param name="properties">The descriptors of the entity's scalar properties.</param>
    /// <param name="navigations">The descriptors of the entity's navigations.</param>
    /// <exception cref="ArgumentException">
    /// <paramref name="create"/> does not call the parameterless constructor of <typeparamref name="T"/>, or two
    /// descriptors share a name.
    /// </exception>
    internal GraphQLEntitySet(
        string name,
        Expression<Func<T>>? create,
        Func<T>? createInstance,
        IReadOnlyList<GraphQLProperty<T>> properties,
        IReadOnlyList<GraphQLNavigation<T>> navigations)
        : base(name)
    {
        ArgumentNullException.ThrowIfNull(properties);
        ArgumentNullException.ThrowIfNull(navigations);
        if (create is not null)
        {
            CreateExpression = create.Body as NewExpression;
            if (CreateExpression is not { Arguments.Count: 0 } || CreateExpression.Type != typeof(T))
            {
                throw new ArgumentException($"'{create}' must call the parameterless constructor of {typeof(T).Name}.", nameof(create));
            }
        }

        CreateInstance = createInstance;
        Properties = properties;
        Navigations = navigations;
        _properties = ToDictionary(properties, p => p.Name);
        _navigations = ToDictionary(navigations, n => n.Name);
    }

    /// <inheritdoc/>
    internal override Type ClrType => typeof(T);

    /// <inheritdoc/>
    internal override NewExpression? CreateExpression { get; }

    /// <inheritdoc/>
    internal override bool CanCreateInstance => CreateInstance is not null;

    /// <summary>
    /// Gets the factory of new, empty entities, or <see langword="null"/> if entities cannot be created over GraphQL.
    /// </summary>
    internal Func<T>? CreateInstance { get; }

    /// <summary>
    /// Gets the property descriptors, in the order given.
    /// </summary>
    internal IReadOnlyList<GraphQLProperty<T>> Properties { get; }

    /// <summary>
    /// Gets the navigation descriptors, in the order given.
    /// </summary>
    internal IReadOnlyList<GraphQLNavigation<T>> Navigations { get; }

    /// <summary>
    /// Finds a property descriptor by name.
    /// </summary>
    /// <param name="name">The property name.</param>
    /// <returns>The descriptor, or <see langword="null"/>.</returns>
    internal GraphQLProperty<T>? FindProperty(string name) => _properties.GetValueOrDefault(name);

    /// <summary>
    /// Finds a navigation descriptor by name.
    /// </summary>
    /// <param name="name">The navigation name.</param>
    /// <returns>The descriptor, or <see langword="null"/>.</returns>
    internal GraphQLNavigation<T>? FindNavigation(string name) => _navigations.GetValueOrDefault(name);

    /// <inheritdoc/>
    internal override IGraphQLProperty? Property(string name) => FindProperty(name);

    /// <inheritdoc/>
    internal override IGraphQLNavigation? Navigation(string name) => FindNavigation(name);

    /// <inheritdoc/>
    internal override LambdaExpression Where(GraphQLSchemaModel.Entity entity, HotChocolate.Language.IValueNode where, GraphQLOptions options)
        => WhereTranslator.Translate<T>(entity, where, options);

    /// <inheritdoc/>
    internal override TResult Accept<TResult>(IGraphQLSetVisitor<TResult> visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        return visitor.Visit(this);
    }

    /// <inheritdoc/>
    internal override Task<ApiResult<IReadOnlyList<object>>> ListAsync(
        IApiCaller caller,
        LambdaExpression? predicate,
        IReadOnlyList<(IGraphQLProperty Property, bool Descending)> columns,
        int ordered,
        IReadOnlyList<object?>? after,
        EntitySelection selection,
        int take,
        int? collectionLimit,
        CancellationToken cancellationToken)
        => ListAsync(static c => c.Query<T>(), caller, predicate, columns, ordered, after, selection, take, collectionLimit, cancellationToken);

    /// <summary>
    /// Reads a page as <see cref="GraphQLEntitySet.ListAsync"/> does, from the query <paramref name="root"/> starts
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
        IReadOnlyList<(IGraphQLProperty Property, bool Descending)> columns,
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
        IReadOnlyList<(GraphQLProperty<T> Column, bool Descending)> typed =
            [.. columns.Select(c => (c.Property as GraphQLProperty<T> ?? throw new ArgumentException($"'{c.Property.Name}' is not a property of {typeof(T).Name}.", nameof(columns)), c.Descending))];
        var query = Filtered(root(caller), predicate);
        if (after is not null)
        {
            query = query.Where(KeysetPredicate.Build(typed, after));
        }

        for (var i = 0; i < ordered; i++)
        {
            query = typed[i].Column.Order(query, typed[i].Descending, then: i > 0);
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
    /// Counts as <see cref="GraphQLEntitySet.CountAsync"/> does, from the query <paramref name="root"/> starts instead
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
    internal override async Task<ApiResult<IReadOnlyList<object>>> ReadAgainAsync(
        IApiCaller caller,
        IReadOnlyList<IGraphQLProperty> key,
        IReadOnlyList<object> items,
        EntitySelection selection,
        int? collectionLimit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(selection);
        var typedKey = key.Select(k => Typed(k, nameof(key))).ToList();
        var read = new Dictionary<object?[], object>(KeyComparer.Instance);
        foreach (var chunk in items.Chunk(ReadAgainChunkSize))
        {
            var rows = await caller.ReadAgain<T>()
                .Where(AnyKey(typedKey, chunk))
                .Project(selection, collectionLimit)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            if (!rows.IsSuccess)
            {
                return ApiResult<IReadOnlyList<object>>.Failure(rows.Problem!);
            }

            foreach (var row in rows.Value)
            {
                read[KeyValues(typedKey, row)] = row;
            }
        }

        return ApiResult<IReadOnlyList<object>>.Success([.. items.Select(item => read.GetValueOrDefault(KeyValues(typedKey, item))).OfType<object>()]);
    }

    /// <inheritdoc/>
    internal override async Task<ApiResult<object?>> FindAsync(
        IApiCaller caller,
        IReadOnlyList<(IGraphQLProperty Property, object? Value)> key,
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
    internal override object CreateItem(IReadOnlyList<(IGraphQLProperty Property, object? Value)> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var item = (CreateInstance ?? throw new InvalidOperationException($"Entity set '{Name}' cannot create entities."))();
        foreach (var (property, value) in values)
        {
            (property as GraphQLProperty<T> ?? throw new ArgumentException($"'{property.Name}' is not a property of {typeof(T).Name}.", nameof(values)))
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
        IReadOnlyList<(IGraphQLProperty Property, object? Value)> key,
        IReadOnlyList<(IGraphQLProperty Property, object? Value)> values,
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
        IReadOnlyList<(IGraphQLProperty Property, object? Value)> key,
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
    private static object KeyOf(IReadOnlyList<(IGraphQLProperty Property, object? Value)> key)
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

    private static GraphQLProperty<T> Typed(IGraphQLProperty property, string parameterName)
        => property as GraphQLProperty<T> ?? throw new ArgumentException($"'{property.Name}' is not a property of {typeof(T).Name}.", parameterName);

    private static ApiQuery<T> Filtered(ApiQuery<T> query, LambdaExpression? predicate)
        => predicate is null
            ? query
            : query.Where(predicate as Expression<Func<T, bool>>
                ?? throw new ArgumentException($"The predicate is not over {typeof(T).Name}.", nameof(predicate)));

    /// <summary>
    /// Builds <c>e =&gt; key(e) == key(item1) || key(e) == key(item2) ...</c> over the given entities' keys, with the
    /// alternatives as a balanced tree, each value a parameter.
    /// </summary>
    private static Expression<Func<T, bool>> AnyKey(List<GraphQLProperty<T>> key, IReadOnlyList<object> items)
    {
        var entity = Expression.Parameter(typeof(T), "e");
        var alternatives = items
            .Select(item => ParameterReplacer.Inline(KeyPredicate.Of<T>([.. key.Select(p => ((IPropertyDescriptor)p, p.Get((T)item)))]), entity))
            .ToList();
        while (alternatives.Count > 1)
        {
            var paired = new List<Expression>((alternatives.Count + 1) / 2);
            for (var i = 0; i < alternatives.Count; i += 2)
            {
                paired.Add(i + 1 < alternatives.Count ? Expression.OrElse(alternatives[i], alternatives[i + 1]) : alternatives[i]);
            }

            alternatives = paired;
        }

        return Expression.Lambda<Func<T, bool>>(alternatives[0], entity);
    }

    private static object?[] KeyValues(List<GraphQLProperty<T>> key, object item)
        => [.. key.Select(p => p.Get((T)item))];

    private static Dictionary<string, TItem> ToDictionary<TItem>(IReadOnlyList<TItem> items, Func<TItem, string> name)
    {
        var result = new Dictionary<string, TItem>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            ArgumentNullException.ThrowIfNull(item);
            if (!result.TryAdd(name(item), item))
            {
                throw new ArgumentException($"Entity set of {typeof(T).Name} has two descriptors named '{name(item)}'.");
            }
        }

        return result;
    }

    /// <summary>
    /// Compares keys by their values, part by part.
    /// </summary>
    private sealed class KeyComparer : IEqualityComparer<object?[]>
    {
        internal static readonly KeyComparer Instance = new();

        public bool Equals(object?[]? x, object?[]? y) => StructuralComparisons.StructuralEqualityComparer.Equals(x, y);

        public int GetHashCode(object?[] obj) => StructuralComparisons.StructuralEqualityComparer.GetHashCode(obj);
    }
}
