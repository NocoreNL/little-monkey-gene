using System.ComponentModel;
using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// A property of an entity in the neutral descriptor table.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
/// <typeparam name="TValue">The type of the property's value.</typeparam>
/// <remarks>
/// For code the source generator writes; not a supported API, and it can change in any release. The generator
/// ships with the library, so the code it writes always matches this version.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class PropertyEntry<T, TValue> : PropertyEntry<T>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PropertyEntry{T, TValue}"/> class.
    /// </summary>
    /// <param name="name">The property name.</param>
    /// <param name="template">An expression reading the property, for queries.</param>
    /// <param name="get">The compiled reader.</param>
    /// <param name="set">The writer, or <see langword="null"/> if the property cannot be written.</param>
    public PropertyEntry(string name, Expression<Func<T, TValue>> template, Func<T, TValue> get, Action<T, TValue>? set)
        : base(name)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(get);
        Template = template;
        Get = get;
        Set = set;
    }

    /// <summary>
    /// Gets the expression reading the property, for queries.
    /// </summary>
    public Expression<Func<T, TValue>> Template { get; }

    /// <summary>
    /// Gets the compiled reader.
    /// </summary>
    public Func<T, TValue> Get { get; }

    /// <summary>
    /// Gets the writer, or <see langword="null"/> if the property cannot be written.
    /// </summary>
    public Action<T, TValue>? Set { get; }

    /// <inheritdoc/>
    internal override TResult Accept<TResult>(IPropertyEntryVisitor<T, TResult> visitor) => visitor.Visit(this);
}
