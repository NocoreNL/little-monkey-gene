using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// An entity set of entities of type <typeparamref name="T"/>, with the typed access the OData adapter uses
/// instead of reflection.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
internal sealed class ODataEntitySet<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T> : ODataEntitySet
    where T : class
{
    private readonly Dictionary<string, ODataProperty<T>> _properties;
    private readonly Dictionary<string, ODataNavigation<T>> _navigations;

    /// <summary>
    /// Initializes a new instance of the <see cref="ODataEntitySet{T}"/> class from a factory expression alone, which
    /// is compiled for inserts and whose parameterless constructor call is kept for projections.
    /// </summary>
    /// <param name="name">The name of the entity set, as it appears in URLs.</param>
    /// <param name="create">
    /// Creates a new, empty entity, such as <c>() =&gt; new T()</c>. <see langword="null"/> if the entity type has no
    /// constructor the generated code can call, which makes every insert into the set a <c>400 Bad Request</c>.
    /// </param>
    /// <param name="properties">The descriptors of the entity's scalar and owned-reference properties.</param>
    /// <param name="navigations">The descriptors of the entity's navigations.</param>
    /// <exception cref="ArgumentException">Two descriptors share a name.</exception>
    internal ODataEntitySet(
        string name,
        Expression<Func<T>>? create,
        IReadOnlyList<ODataProperty<T>> properties,
        IReadOnlyList<ODataNavigation<T>> navigations)
        : this(name, create, create?.Compile(), properties, navigations)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ODataEntitySet{T}"/> class.
    /// </summary>
    /// <param name="name">The name of the entity set, as it appears in URLs.</param>
    /// <param name="create">
    /// The expression that creates a new, empty entity, such as <c>() =&gt; new T()</c>, whose parameterless
    /// constructor call projections ($expand) build their entities with; <see langword="null"/> if there is none,
    /// which makes every expansion that reaches the type a <c>400 Bad Request</c>.
    /// </param>
    /// <param name="createInstance">
    /// Creates a new, empty entity for inserts, such as the generator's precompiled factory; <see langword="null"/> if
    /// the entity type has no constructor the generated code can call, which makes every insert into the set a
    /// <c>400 Bad Request</c>.
    /// </param>
    /// <param name="properties">The descriptors of the entity's scalar and owned-reference properties.</param>
    /// <param name="navigations">The descriptors of the entity's navigations.</param>
    /// <exception cref="ArgumentException">Two descriptors share a name.</exception>
    internal ODataEntitySet(
        string name,
        Expression<Func<T>>? create,
        Func<T>? createInstance,
        IReadOnlyList<ODataProperty<T>> properties,
        IReadOnlyList<ODataNavigation<T>> navigations)
        : base(name)
    {
        ArgumentNullException.ThrowIfNull(properties);
        ArgumentNullException.ThrowIfNull(navigations);
        Create = createInstance;
        CreateExpression = create?.Body is NewExpression { Arguments.Count: 0 } created && created.Type == typeof(T) ? created : null;
        Properties = properties;
        Navigations = navigations;
        _properties = ToDictionary(properties, p => p.Name);
        _navigations = ToDictionary(navigations, n => n.Name);
    }

    /// <inheritdoc/>
    internal override Type ClrType => typeof(T);

    /// <inheritdoc/>
    internal override bool CanCreate => Create is not null;

    /// <summary>
    /// Gets the factory of new, empty entities, or <see langword="null"/> if entities cannot be created over OData.
    /// </summary>
    internal Func<T>? Create { get; }

    /// <summary>
    /// Gets the parameterless constructor call that creates an entity, from which a projection builds the entities it
    /// reads; <see langword="null"/> if the set has no factory, or its factory is not a parameterless <c>new T()</c>.
    /// </summary>
    internal NewExpression? CreateExpression { get; }

    /// <summary>
    /// Gets the property descriptors, in the order given.
    /// </summary>
    internal IReadOnlyList<ODataProperty<T>> Properties { get; }

    /// <summary>
    /// Gets the navigation descriptors, in the order given.
    /// </summary>
    internal IReadOnlyList<ODataNavigation<T>> Navigations { get; }

    /// <summary>
    /// Finds a property descriptor by name.
    /// </summary>
    /// <param name="name">The property name.</param>
    /// <returns>The descriptor, or <see langword="null"/>.</returns>
    internal ODataProperty<T>? FindProperty(string name) => _properties.GetValueOrDefault(name);

    /// <summary>
    /// Finds a navigation descriptor by name.
    /// </summary>
    /// <param name="name">The navigation name.</param>
    /// <returns>The descriptor, or <see langword="null"/>.</returns>
    internal ODataNavigation<T>? FindNavigation(string name) => _navigations.GetValueOrDefault(name);

    /// <inheritdoc/>
    internal override IPropertyDescriptor? Property(string name) => FindProperty(name);

    /// <inheritdoc/>
    internal override INavigationDescriptor? Navigation(string name) => FindNavigation(name);

    /// <inheritdoc/>
    internal override bool CanExpand(IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        return CreateExpression is not null && keys.All(k => FindProperty(k) is { CanProject: true });
    }

    /// <inheritdoc/>
    internal override ApiQuery<TRoot> Order<TRoot>(ApiQuery<TRoot> query, LambdaExpression path, string property, bool descending, bool then)
    {
        var descriptor = FindProperty(property)
            ?? throw ODataRequestException.BadRequest($"$orderby: '{property}' is not a property of {typeof(T).Name}.");
        return descriptor.Order(query, path, descending, then);
    }

    /// <inheritdoc/>
    internal override NavigationOrdering OrderingKey<TRoot>(LambdaExpression path, string property, bool descending)
    {
        var descriptor = FindProperty(property)
            ?? throw ODataRequestException.BadRequest($"$orderby: '{property}' is not a property of {typeof(T).Name}.");
        return descriptor.OrderingKey<TRoot>(path, descending);
    }

    /// <inheritdoc/>
    internal override Task AcceptAsync(IODataSetVisitor visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        return visitor.VisitAsync(this);
    }

    /// <inheritdoc/>
    internal override TResult Accept<TResult>(IODataSetVisitor<TResult> visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        return visitor.Visit(this);
    }

    /// <summary>
    /// Makes the exception that refuses an insert into a set whose entities cannot be created.
    /// </summary>
    /// <returns>The exception, which the request handler turns into <c>400 Bad Request</c>.</returns>
    internal ODataRequestException CannotCreate()
        => ODataRequestException.BadRequest($"Entity set '{Name}' cannot be created over OData: {typeof(T).Name} has no constructor without parameters that the generated code can call.");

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
}
