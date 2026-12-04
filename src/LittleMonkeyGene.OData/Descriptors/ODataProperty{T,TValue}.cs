using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// A property of type <typeparamref name="TValue"/>, with the typed access the OData adapter uses instead of
/// reflection.
/// </summary>
/// <typeparam name="T">The type that declares the property.</typeparam>
/// <typeparam name="TValue">The type of the property's value.</typeparam>
public sealed class ODataProperty<T, TValue> : ODataProperty<T>
    where T : class
{
    private readonly Expression<Func<T, TValue>> _template;
    private readonly Func<T, TValue> _get;
    private readonly Action<T, TValue>? _set;

    /// <summary>
    /// Initializes a new instance of the <see cref="ODataProperty{T, TValue}"/> class.
    /// </summary>
    /// <param name="name">The name of the property.</param>
    /// <param name="template">The property read as an expression, such as <c>p =&gt; p.Price</c>.</param>
    /// <param name="get">Reads the property.</param>
    /// <param name="set">Writes the property, or <see langword="null"/> if it has no setter.</param>
    public ODataProperty(string name, Expression<Func<T, TValue>> template, Func<T, TValue> get, Action<T, TValue>? set)
        : base(name)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(get);
        _template = template;
        _get = get;
        _set = set;
    }

    /// <inheritdoc/>
    public override Type ValueType => typeof(TValue);

    /// <inheritdoc/>
    public override bool CanWrite => _set is not null;

    /// <inheritdoc/>
    internal override Expression Access(Expression instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return ParameterReplacer.Inline(_template, instance);
    }

    /// <inheritdoc/>
    internal override Expression Literal(object? value)
    {
        var parameter = Convert(value);

        // The compiler captures the local in a closure, so the body reads a field of a constant: EF parameterises it.
        Expression<Func<TValue>> holder = () => parameter;
        return holder.Body;
    }

    /// <inheritdoc/>
    internal override ApiQuery<TRoot> Order<TRoot>(ApiQuery<TRoot> query, LambdaExpression path, bool descending, bool then)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(path);
        if (path.Parameters.Count != 1 || path.Parameters[0].Type != typeof(TRoot) || path.ReturnType != typeof(T))
        {
            throw new ArgumentException(
                $"The path to '{Name}' must lead from {typeof(TRoot).Name} to {typeof(T).Name}.",
                nameof(path));
        }

        var key = Expression.Lambda<Func<TRoot, TValue>>(Access(path.Body), path.Parameters);
        return (descending, then) switch
        {
            (false, false) => query.OrderBy(key),
            (true, false) => query.OrderByDescending(key),
            (false, true) => query.ThenBy(key),
            (true, true) => query.ThenByDescending(key),
        };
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

    private TValue Convert(object? value)
        => ValueConverter.TryConvert(value, out TValue result)
            ? result
            : throw new ODataTranslationException(
                $"The value '{value}' is not valid for property '{Name}' of type {TypeNames.Of(typeof(TValue))}.");
}
