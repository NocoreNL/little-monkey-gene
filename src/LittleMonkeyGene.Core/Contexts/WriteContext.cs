using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace LittleMonkeyGene;

/// <summary>
/// The context of a write to one entity.
/// </summary>
/// <typeparam name="T">The entity type being written.</typeparam>
public sealed class WriteContext<T> : HookContext
    where T : class
{
    private PropertyValues? _originalValues;
    private IReadOnlySet<string> _changedProperties = new HashSet<string>();

    /// <summary>
    /// Initializes a new instance of the <see cref="WriteContext{T}"/> class. Only the library creates one.
    /// </summary>
    internal WriteContext()
    {
    }

    /// <summary>
    /// Gets the write that is being performed.
    /// </summary>
    public required Operation Operation { get; init; }

    /// <summary>
    /// Gets the values the entity had when it was loaded, on an update, replace or delete; <see langword="null"/> on an
    /// insert.
    /// </summary>
    public PropertyValues? OriginalValues { get => _originalValues; init => _originalValues = value; }

    /// <summary>
    /// Gets the names of the properties the write changes; members of owned types are named like <c>Address.City</c>. Empty when nothing is known to change, as on an insert or a delete.
    /// </summary>
    public IReadOnlySet<string> ChangedProperties { get => _changedProperties; init => _changedProperties = value; }

    /// <summary>
    /// Gets a view of this context for a hook written against a base type or interface of the entity: every member is
    /// the same, <see cref="HookContext.Items"/>, <see cref="OriginalValues"/> and <see cref="ChangedProperties"/>
    /// the same objects, and <see cref="HookContext.EntityType"/> still the entity's type.
    /// </summary>
    /// <typeparam name="TBase">The base type or interface the hook is written against.</typeparam>
    /// <returns>The view; taken per hook call, so it sees the changes of the current attempt.</returns>
    internal WriteContext<TBase> As<TBase>()
        where TBase : class
        => new()
        {
            User = User,
            DbContext = DbContext,
            EntityType = EntityType,
            CancellationToken = CancellationToken,
            Invocation = Invocation,
            Items = Items,
            Operation = Operation,
            OriginalValues = _originalValues,
            ChangedProperties = _changedProperties,
        };

    /// <summary>
    /// Replaces what the write changes with what one attempt found: the execution strategy may run a write more than
    /// once, each time on a freshly loaded entity, and the hooks must see the values of the current attempt.
    /// </summary>
    /// <param name="originalValues">The values the entity had when this attempt loaded it.</param>
    /// <param name="changedProperties">The names of the properties this attempt changes.</param>
    internal void SetChanges(PropertyValues originalValues, IReadOnlySet<string> changedProperties)
    {
        _originalValues = originalValues;
        _changedProperties = changedProperties;
    }
}
