using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// An entity set of entities of type <typeparamref name="T"/>, with the typed access the OData adapter uses
/// instead of reflection.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
public sealed class ODataEntitySet<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T> : ODataEntitySet
    where T : class
{
    private readonly Dictionary<string, ODataProperty<T>> _properties;
    private readonly Dictionary<string, ODataNavigation<T>> _navigations;

    /// <summary>
    /// Initializes a new instance of the <see cref="ODataEntitySet{T}"/> class.
    /// </summary>
    /// <param name="name">The name of the entity set, as it appears in URLs.</param>
    /// <param name="create">
    /// Creates a new, empty entity, for inserts; <see langword="null"/> if the entity type has no constructor the
    /// generated code can call, which makes every insert into the set a <c>400 Bad Request</c>.
    /// </param>
    /// <param name="properties">The descriptors of the entity's scalar and owned-reference properties.</param>
    /// <param name="navigations">The descriptors of the entity's navigations.</param>
    /// <exception cref="ArgumentException">Two descriptors share a name.</exception>
    public ODataEntitySet(
        string name,
        Func<T>? create,
        IReadOnlyList<ODataProperty<T>> properties,
        IReadOnlyList<ODataNavigation<T>> navigations)
        : base(name)
    {
        ArgumentNullException.ThrowIfNull(properties);
        ArgumentNullException.ThrowIfNull(navigations);
        Create = create;
        Properties = properties;
        Navigations = navigations;
        _properties = ToDictionary(properties, p => p.Name);
        _navigations = ToDictionary(navigations, n => n.Name);
    }

    /// <inheritdoc/>
    public override Type ClrType => typeof(T);

    /// <summary>
    /// Gets the factory of new, empty entities, or <see langword="null"/> if entities cannot be created over OData.
    /// </summary>
    internal Func<T>? Create { get; }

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
    internal override bool TryGetPropertyType(string name, [NotNullWhen(true)] out Type? valueType)
    {
        valueType = FindProperty(name)?.ValueType;
        return valueType is not null;
    }

    /// <inheritdoc/>
    internal override bool TryGetNavigation(string name, [NotNullWhen(true)] out Type? targetType, out bool isCollection)
    {
        var navigation = FindNavigation(name);
        targetType = navigation?.TargetType;
        isCollection = navigation?.IsCollection ?? false;
        return targetType is not null;
    }

    /// <inheritdoc/>
    internal override Expression? Access(Expression instance, string member)
        => FindProperty(member)?.Access(instance) ?? FindNavigation(member)?.Access(instance);

    /// <inheritdoc/>
    internal override Expression Literal(string property, object? value)
        => (FindProperty(property) ?? throw NoDescriptor(property)).Literal(value);

    /// <inheritdoc/>
    internal override Expression Any(Expression instance, string navigation, Func<ParameterExpression, Expression>? body)
    {
        var descriptor = FindNavigation(navigation) ?? throw NoDescriptor(navigation);
        return descriptor.Any(descriptor.Access(instance), body);
    }

    /// <inheritdoc/>
    internal override Expression All(Expression instance, string navigation, Func<ParameterExpression, Expression> body)
    {
        var descriptor = FindNavigation(navigation) ?? throw NoDescriptor(navigation);
        return descriptor.All(descriptor.Access(instance), body);
    }

    /// <inheritdoc/>
    internal override ApiQuery<TRoot> Order<TRoot>(ApiQuery<TRoot> query, LambdaExpression path, string property, bool descending, bool then)
    {
        var descriptor = FindProperty(property)
            ?? throw new ODataTranslationException($"$orderby: '{property}' is not a property of {typeof(T).Name}.");
        return descriptor.Order(query, path, descending, then);
    }

    /// <inheritdoc/>
    internal override Task AcceptAsync(IODataSetVisitor visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        return visitor.VisitAsync(this);
    }

    /// <summary>
    /// Makes the exception that refuses an insert into a set whose entities cannot be created.
    /// </summary>
    /// <returns>The exception, which the request handler turns into <c>400 Bad Request</c>.</returns>
    internal ODataTranslationException CannotCreate()
        => new($"Entity set '{Name}' cannot be created over OData: {typeof(T).Name} has no constructor without parameters that the generated code can call.");

    private static ODataTranslationException NoDescriptor(string member)
        => new($"$filter: '{member}' is not a member of {typeof(T).Name}.");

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
