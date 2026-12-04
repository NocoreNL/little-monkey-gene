using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// An entity set of entities of type <typeparamref name="T"/>, with the typed access the GraphQL adapter uses
/// instead of reflection.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
public sealed class GraphQLEntitySet<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T> : GraphQLEntitySet
    where T : class
{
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
    public GraphQLEntitySet(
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
    public override Type ClrType => typeof(T);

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
    internal override bool TryGetProperty(string name, [NotNullWhen(true)] out Type? valueType, out bool canWrite, out bool canProject)
    {
        var property = FindProperty(name);
        valueType = property?.ValueType;
        canWrite = property?.CanWrite ?? false;
        canProject = property?.CanProject ?? false;
        return valueType is not null;
    }

    /// <inheritdoc/>
    internal override Func<object, object?> Reader(string name)
    {
        var property = FindProperty(name)
            ?? throw new ArgumentException($"Entity set of {typeof(T).Name} has no property descriptor named '{name}'.", nameof(name));
        return item => property.Get((T)item);
    }

    /// <inheritdoc/>
    internal override bool TryGetNavigation(string name, [NotNullWhen(true)] out Type? targetType, out bool isCollection, out bool canProject)
    {
        var navigation = FindNavigation(name);
        targetType = navigation?.TargetType;
        isCollection = navigation?.IsCollection ?? false;
        canProject = navigation?.CanProject ?? false;
        return targetType is not null;
    }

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
