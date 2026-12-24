using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// The properties an update sets, each with its new value. Properties that are not set keep the value the database holds.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
public sealed class Changes<T>
    where T : class
{
    private readonly List<PropertyChange> _list = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="Changes{T}"/> class. Only the library creates one.
    /// </summary>
    internal Changes()
    {
    }

    /// <summary>
    /// Gets the changes, in the order they were set.
    /// </summary>
    internal IReadOnlyList<PropertyChange> List => _list;

    /// <summary>
    /// Sets a property, or a property of an owned value such as <c>a =&gt; a.Address.City</c>, to a new value.
    /// </summary>
    /// <typeparam name="TValue">The type of the property.</typeparam>
    /// <param name="member">The property, as a chain of member accesses from the entity.</param>
    /// <param name="value">The new value.</param>
    /// <returns>These changes.</returns>
    /// <exception cref="ArgumentException">
    /// The expression is not a chain of member accesses from the entity, or the property is already set.
    /// </exception>
    public Changes<T> Set<TValue>(Expression<Func<T, TValue>> member, TValue value)
    {
        ArgumentNullException.ThrowIfNull(member);
        var path = new List<string>();
        var current = member.Body;
        while (current is MemberExpression access)
        {
            path.Add(access.Member.Name);
            current = access.Expression;
        }

        if (path.Count == 0 || current != member.Parameters[0])
        {
            throw new ArgumentException(
                $"A change must name a property of {typeof(T).Name} as a chain of members, such as e => e.Name; '{member}' does not.",
                nameof(member));
        }

        path.Reverse();
        return Append(path, value, nameof(member));
    }

    /// <summary>
    /// Sets a property, named by its path of member names from the entity, to a new value, as an adapter that reads
    /// the changes from a request does. The value is not checked here; the update checks it against the property.
    /// </summary>
    /// <param name="path">The property's path, such as <c>["Address", "City"]</c>.</param>
    /// <param name="value">The new value.</param>
    /// <returns>These changes.</returns>
    /// <exception cref="ArgumentException">The path is empty, or the property is already set.</exception>
    internal Changes<T> Add(IReadOnlyList<string> path, object? value)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.Count == 0)
        {
            throw new ArgumentException("A change must name a property.", nameof(path));
        }

        return Append(path, value, nameof(path));
    }

    /// <summary>
    /// Adds a change unless its property is already set.
    /// </summary>
    /// <param name="path">The property's path, not empty.</param>
    /// <param name="value">The new value.</param>
    /// <param name="parameterName">The name of the public caller's parameter that names the property, for the exception.</param>
    /// <returns>These changes.</returns>
    /// <exception cref="ArgumentException">The property is already set.</exception>
    private Changes<T> Append(IReadOnlyList<string> path, object? value, string parameterName)
    {
        if (_list.Exists(c => c.Path.SequenceEqual(path, StringComparer.Ordinal)))
        {
            throw new ArgumentException($"The property '{string.Join('.', path)}' is already set.", parameterName);
        }

        _list.Add(new PropertyChange(path, value));
        return this;
    }
}
