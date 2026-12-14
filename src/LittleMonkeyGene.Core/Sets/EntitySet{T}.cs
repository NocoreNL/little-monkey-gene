using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;

namespace LittleMonkeyGene;

/// <summary>
/// An entity set of entities of type <typeparamref name="T"/>, with the typed access both adapters use instead of
/// reflection.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
internal sealed class EntitySet<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T> : EntitySet
    where T : class
{
    private readonly Dictionary<string, EntityProperty<T>> _properties;
    private readonly Dictionary<string, EntityNavigation<T>> _navigations;

    // Built on the first use of WithoutNavigations; a race builds it twice, to the same effect.
    private Func<T, T>? _copy;

    /// <summary>
    /// Initializes a new instance of the <see cref="EntitySet{T}"/> class.
    /// </summary>
    /// <param name="name">The name of the entity set.</param>
    /// <param name="create">
    /// The expression that creates a new, empty entity, such as <c>() =&gt; new T()</c>, whose parameterless
    /// constructor call projections build their entities with; <see langword="null"/> if there is none. Any other
    /// expression is kept as it is, but gives no constructor call, so entities of the set cannot be projected.
    /// </param>
    /// <param name="createInstance">
    /// Creates a new, empty entity for inserts, such as the generator's precompiled factory; <see langword="null"/> if
    /// the entity type has no constructor the generated code can call, so that entities of the set cannot be inserted.
    /// </param>
    /// <param name="properties">The descriptors of the entity's scalar and owned-reference properties.</param>
    /// <param name="navigations">The descriptors of the entity's navigations.</param>
    /// <exception cref="ArgumentException">Two descriptors share a name.</exception>
    internal EntitySet(
        string name,
        Expression<Func<T>>? create,
        Func<T>? createInstance,
        IReadOnlyList<EntityProperty<T>> properties,
        IReadOnlyList<EntityNavigation<T>> navigations)
        : base(name)
    {
        ArgumentNullException.ThrowIfNull(properties);
        ArgumentNullException.ThrowIfNull(navigations);
        CreateInstance = createInstance;
        CreateExpression = create?.Body is NewExpression { Arguments.Count: 0 } created && created.Type == typeof(T) ? created : null;
        Properties = properties;
        Navigations = navigations;
        _properties = ToDictionary(properties, p => p.Name);
        _navigations = ToDictionary(navigations, n => n.Name);
    }

    /// <summary>
    /// Gets the path from an entity to itself, <c>e =&gt; e</c>, along which a property of the set's own entities is
    /// ordered; one instance per entity type.
    /// </summary>
    internal static Expression<Func<T, T>> Identity { get; } = e => e;

    /// <inheritdoc/>
    internal override Type ClrType => typeof(T);

    /// <inheritdoc/>
    internal override NewExpression? CreateExpression { get; }

    /// <inheritdoc/>
    internal override bool CanCreate => CreateInstance is not null;

    /// <summary>
    /// Gets the factory of new, empty entities, or <see langword="null"/> if entities of the set cannot be created.
    /// </summary>
    internal Func<T>? CreateInstance { get; }

    /// <summary>
    /// Gets the property descriptors, in the order given.
    /// </summary>
    internal IReadOnlyList<EntityProperty<T>> Properties { get; }

    /// <summary>
    /// Gets the navigation descriptors, in the order given.
    /// </summary>
    internal IReadOnlyList<EntityNavigation<T>> Navigations { get; }

    /// <summary>
    /// Finds a property descriptor by name.
    /// </summary>
    /// <param name="name">The property name.</param>
    /// <returns>The descriptor, or <see langword="null"/>.</returns>
    internal EntityProperty<T>? FindProperty(string name) => _properties.GetValueOrDefault(name);

    /// <summary>
    /// Finds a navigation descriptor by name.
    /// </summary>
    /// <param name="name">The navigation name.</param>
    /// <returns>The descriptor, or <see langword="null"/>.</returns>
    internal EntityNavigation<T>? FindNavigation(string name) => _navigations.GetValueOrDefault(name);

    /// <inheritdoc/>
    internal override EntityProperty? Descriptor(string name) => FindProperty(name);

    /// <inheritdoc/>
    internal override EntityNavigation? NavigationDescriptor(string name) => FindNavigation(name);

    /// <inheritdoc/>
    internal override bool CanProject(IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        return CreateExpression is not null && keys.All(k => FindProperty(k) is { CanProject: true });
    }

    /// <inheritdoc/>
    internal override TResult Accept<TResult>(IEntitySetVisitor<TResult> visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        return visitor.Visit(this);
    }

    /// <inheritdoc/>
    internal override object CreateItem(IReadOnlyList<(EntityProperty Property, object? Value)> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var item = (CreateInstance ?? throw new InvalidOperationException($"Entity set '{Name}' cannot create entities."))();
        foreach (var (property, value) in values)
        {
            Typed(property, nameof(values)).Set(item, value);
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
    internal override async Task<ApiResult<Versioned<object>>> UpdateAsync(
        IApiCaller caller,
        object key,
        IReadOnlyList<PropertyChange> changes,
        ConcurrencyToken? expected,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(changes);
        var result = await caller.UpdateAsync<T>(
            key,
            c =>
            {
                foreach (var change in changes)
                {
                    c.Add(change.Path, change.Value);
                }
            },
            expected,
            cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? ApiResult<Versioned<object>>.Success(new Versioned<object>(result.Value.Item, result.Value.Token))
            : ApiResult<Versioned<object>>.Failure(result.Problem!);
    }

    /// <inheritdoc/>
    internal override Task<ApiResult> DeleteAsync(IApiCaller caller, object key, ConcurrencyToken? expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(key);
        return caller.DeleteAsync<T>(key, expected, cancellationToken);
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
        var predicate = KeyPredicate.Of<T>([.. key.Select(k => ((IPropertyDescriptor)Typed(k.Property, nameof(key)), k.Value))]);
        var result = await caller.Query<T>()
            .Where(predicate)
            .Project(selection, collectionLimit)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        return result.IsSuccess ? ApiResult<object?>.Success(result.Value) : ApiResult<object?>.Failure(result.Problem!);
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

    private static EntityProperty<T> Typed(EntityProperty property, string parameterName)
        => property as EntityProperty<T> ?? throw new ArgumentException($"'{property.Name}' is not a property of {typeof(T).Name}.", parameterName);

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
    /// Compiles <c>row =&gt; new T { P1 = row.P1, ... }</c> over every property a projection can set, bound as
    /// projections bind them, so that a property whose setter is not public is copied too.
    /// </summary>
    private Func<T, T> Copier()
    {
        var create = CreateExpression ?? throw new InvalidOperationException($"Entity set '{Name}' cannot create entities.");
        var row = Expression.Parameter(typeof(T), "row");
        var bindings = new List<MemberBinding>();
        var bound = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in Properties)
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
