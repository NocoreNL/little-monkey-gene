using System.Linq.Expressions;
using System.Reflection;

namespace LittleMonkeyGene;

/// <summary>
/// A property of type <typeparamref name="TValue"/>, with the typed access the GraphQL adapter uses instead of
/// reflection.
/// </summary>
/// <typeparam name="T">The type that declares the property.</typeparam>
/// <typeparam name="TValue">The type of the property's value.</typeparam>
public sealed class GraphQLProperty<T, TValue> : GraphQLProperty<T>
    where T : class
{
    private readonly Expression<Func<T, TValue>> _template;
    private readonly Func<T, TValue> _get;
    private readonly Action<T, TValue>? _set;
    private readonly Expression<Func<T, int>>? _nullRank;

    /// <summary>
    /// Initializes a new instance of the <see cref="GraphQLProperty{T, TValue}"/> class.
    /// </summary>
    /// <param name="name">The name of the property.</param>
    /// <param name="template">The property read as an expression, such as <c>p =&gt; p.Price</c>.</param>
    /// <param name="get">Reads the property.</param>
    /// <param name="set">Writes the property, or <see langword="null"/> if it has no public setter.</param>
    public GraphQLProperty(string name, Expression<Func<T, TValue>> template, Func<T, TValue> get, Action<T, TValue>? set)
        : base(name)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(get);
        _template = template;
        _get = get;
        _set = set;

        // What EntitySelection accepts as a member: a property with a setter, read on the template's own parameter.
        CanProject = template.Body is MemberExpression { Member: PropertyInfo { SetMethod: not null } } read
            && read.Expression == template.Parameters[0];

        // The null rank of a value that can be null, e => e.Property == null ? 0 : 1, ordered before the property
        // itself so that every provider puts null where the keyset predicate expects it. Its constants are fixed
        // ranks, not argument values.
        if (!typeof(TValue).IsValueType || Nullable.GetUnderlyingType(typeof(TValue)) is not null)
        {
            _nullRank = Expression.Lambda<Func<T, int>>(
                Expression.Condition(
                    Expression.Equal(template.Body, Expression.Constant(null, typeof(TValue))),
                    Expression.Constant(0),
                    Expression.Constant(1)),
                template.Parameters);
        }
    }

    /// <inheritdoc/>
    public override Type ValueType => typeof(TValue);

    /// <inheritdoc/>
    public override bool CanWrite => _set is not null;

    /// <inheritdoc/>
    internal override LambdaExpression Template => _template;

    /// <inheritdoc/>
    internal override bool CanProject { get; }

    /// <inheritdoc/>
    internal override Expression Access(Expression instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return ParameterReplacer.Inline(_template, instance);
    }

    /// <inheritdoc/>
    internal override Expression Literal(object? value)
        => Literals.Of(Convert(value)); // A closure of Literals, not of this class: its type must not name the entity type.

    /// <inheritdoc/>
    internal override ApiQuery<T> Order(ApiQuery<T> query, bool descending, bool then, bool nullable)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (nullable && _nullRank is not null)
        {
            // The rank in the property's direction: null (0) first ascending, last descending.
            query = Order(query, _nullRank, descending, then);
            then = true;
        }

        return Order(query, _template, descending, then);
    }

    /// <inheritdoc/>
    internal override object? Get(T item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return _get(item);
    }

    /// <inheritdoc/>
    internal override void Set(T item, object? value)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_set is null)
        {
            throw new InvalidOperationException($"Property '{Name}' of {typeof(T).Name} has no setter.");
        }

        _set(item, Convert(value));
    }

    private static ApiQuery<T> Order<TKey>(ApiQuery<T> query, Expression<Func<T, TKey>> key, bool descending, bool then)
        => (descending, then) switch
        {
            (false, false) => query.OrderBy(key),
            (true, false) => query.OrderByDescending(key),
            (false, true) => query.ThenBy(key),
            (true, true) => query.ThenByDescending(key),
        };

    private TValue Convert(object? value)
        => GraphQLValueConverter.TryConvert(value, out TValue result)
            ? result
            : throw new GraphQLBadRequestException(
                $"The value '{Excerpt.Of(value)}' is not valid for property '{Name}' of type {TypeNames.Of(typeof(TValue))}.");
}
