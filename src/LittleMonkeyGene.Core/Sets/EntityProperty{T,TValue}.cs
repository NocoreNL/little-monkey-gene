using System.Linq.Expressions;
using System.Reflection;

namespace LittleMonkeyGene;

/// <summary>
/// A property of type <typeparamref name="TValue"/>, with the typed access both adapters use instead of reflection.
/// </summary>
/// <typeparam name="T">The type that declares the property.</typeparam>
/// <typeparam name="TValue">The type of the property's value.</typeparam>
internal sealed class EntityProperty<T, TValue> : EntityProperty<T>
    where T : class
{
    private readonly Expression<Func<T, TValue>> _template;
    private readonly Func<T, TValue> _get;
    private readonly Action<T, TValue>? _set;
    private readonly AdapterProtocol _protocol;

    /// <summary>
    /// Initializes a new instance of the <see cref="EntityProperty{T, TValue}"/> class.
    /// </summary>
    /// <param name="name">The name of the property.</param>
    /// <param name="template">The property read as an expression, such as <c>p =&gt; p.Price</c>.</param>
    /// <param name="get">Reads the property.</param>
    /// <param name="set">Writes the property, or <see langword="null"/> if it has no setter the generated code can call.</param>
    /// <param name="protocol">Converts the values the adapter gives, and makes its exception for one that does not fit.</param>
    internal EntityProperty(string name, Expression<Func<T, TValue>> template, Func<T, TValue> get, Action<T, TValue>? set, AdapterProtocol protocol)
        : base(name)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(get);
        ArgumentNullException.ThrowIfNull(protocol);
        _template = template;
        _get = get;
        _set = set;
        _protocol = protocol;

        // What EntitySelection accepts as a member: a property with a setter, read on the template's own parameter.
        CanProject = template.Body is MemberExpression { Member: PropertyInfo { SetMethod: not null } } read
            && read.Expression == template.Parameters[0];
    }

    /// <inheritdoc/>
    internal override Type ValueType => typeof(TValue);

    /// <inheritdoc/>
    internal override bool IsValueType => typeof(TValue).IsValueType;

    /// <inheritdoc/>
    internal override object? DefaultValue => default(TValue);

    /// <inheritdoc/>
    internal override bool CanWrite => _set is not null;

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
    internal override object? ClrValue(object? value) => Convert(value);

    /// <inheritdoc/>
    internal override ApiQuery<TRoot> Order<TRoot>(ApiQuery<TRoot> query, LambdaExpression path, bool descending, bool then)
    {
        ArgumentNullException.ThrowIfNull(query);
        return query.Sort(Key<TRoot>(path), descending, then);
    }

    /// <inheritdoc/>
    internal override NavigationOrdering OrderingKey<TRoot>(LambdaExpression path, bool descending)
        => new(Key<TRoot>(path), descending);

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

    private TValue Convert(object? value)
        => _protocol.TryConvert(value, typeof(TValue), out var converted)
            ? (TValue)converted! // A boxed T unboxes to T and to T?; null is only ever given for a type that accepts it.
            : throw _protocol.BadValue(
                $"The value '{Excerpt.Of(value)}' is not valid for property '{Name}' of type {TypeNames.Of(typeof(TValue))}.");

    private Expression<Func<TRoot, TValue>> Key<TRoot>(LambdaExpression path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.Parameters.Count != 1 || path.Parameters[0].Type != typeof(TRoot) || path.ReturnType != typeof(T))
        {
            throw new ArgumentException(
                $"The path to '{Name}' must lead from {typeof(TRoot).Name} to {typeof(T).Name}.",
                nameof(path));
        }

        return Expression.Lambda<Func<TRoot, TValue>>(Access(path.Body), path.Parameters);
    }
}
