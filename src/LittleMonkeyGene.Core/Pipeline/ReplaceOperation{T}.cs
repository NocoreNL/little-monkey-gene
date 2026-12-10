using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace LittleMonkeyGene;

/// <summary>
/// The replace of one entity by an item, through the update hooks: the key and the new values are read from the item,
/// which is never tracked. Every property a caller may set is copied, members of owned references included; keys,
/// generated values, concurrency tokens, shadow properties, owned collections and complex properties keep the values
/// the database holds.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
internal sealed class ReplaceOperation<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T> : ChangeOperation<T>
    where T : class
{
    private readonly T _item;
    private object? _key;
    private List<PropertyChange>? _changes;
    private IEntityType? _type;

    /// <summary>
    /// Initializes a new instance of the <see cref="ReplaceOperation{T}"/> class.
    /// </summary>
    /// <param name="binding">The hooks of the entity type.</param>
    /// <param name="item">The item that holds the key and the new values.</param>
    /// <param name="expected">The concurrency token the caller read the entity with, if any.</param>
    internal ReplaceOperation(EntityBinding<T> binding, T item, ConcurrencyToken? expected)
        : base(binding, expected)
    {
        _item = item;
    }

    /// <inheritdoc/>
    private protected override object Key => _key ?? throw NotChecked();

    /// <inheritdoc/>
    private protected override IReadOnlyList<PropertyChange> Changes => _changes ?? throw NotChecked();

    /// <inheritdoc/>
    /// <remarks>The item's owned value is copied even when the entity has none yet.</remarks>
    private protected override bool CreatesOwnedValues => true;

    /// <inheritdoc/>
    /// <remarks>Reads the key and the values to copy from the item, through the model's getters.</remarks>
    internal override Problem? Check(DbContext db)
    {
        var type = ChangedType(db);
        if (RelatedEntities.Refuse(type, _item, Binding.SetName) is { } related)
        {
            return related;
        }

        var key = type.FindPrimaryKey()?.Properties
            ?? throw new InvalidOperationException($"The entities of '{Binding.SetName}' have no key.");
        var values = key.Select(property => property.GetGetter().GetClrValue(_item)).ToArray();
        if (Array.IndexOf(values, null) is var missing and >= 0)
        {
            return new Problem(ProblemKind.Invalid, $"An item for '{Binding.SetName}' must carry its key; '{key[missing].Name}' has no value.");
        }

        _key = values.Length == 1 ? values[0]! : values;

        _changes = [];
        Copy(Binding.Model, type, _item, [], _changes);
        return base.Check(db);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The entity must be of exactly the item's type: an item of another type has other properties to copy, so the
    /// entity would keep values the caller meant to replace, or get values its type does not have.
    /// </remarks>
    internal override async Task<(Problem? Problem, T? Target)> LocateAsync(WriteContext<T> context, OperationScope scope, CancellationToken ct)
    {
        var (problem, target) = await base.LocateAsync(context, scope, ct).ConfigureAwait(false);
        if (target is not null && target.GetType() != _item.GetType())
        {
            return (
                new Problem(
                    ProblemKind.Invalid,
                    $"The entity with key {KeyText.Format(Key)} is a {target.GetType().Name}, not a {_item.GetType().Name}; replace it with an item of its own type."),
                null);
        }

        return (problem, target);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The item's own mapped type, which may derive from <typeparamref name="T"/>: its properties are all copied.
    /// </remarks>
    private protected override IEntityType ChangedType(DbContext db)
    {
        if (_type is null)
        {
            var declared = base.ChangedType(db);
            _type = declared.GetDerivedTypesInclusive().FirstOrDefault(derived => derived.ClrType == _item.GetType())
                ?? throw new InvalidOperationException($"{_item.GetType().Name} is not an entity type of {db.GetType().Name}.");
        }

        return _type;
    }

    /// <summary>
    /// Adds a change for every property of a value that a replace copies, and for those of its owned references. A
    /// hidden property is not copied: the caller cannot write it, so the entity keeps its database value.
    /// </summary>
    /// <param name="model">The hook table, which says which properties are hidden.</param>
    /// <param name="type">The entity type of the value.</param>
    /// <param name="value">The item, or one of its owned values.</param>
    /// <param name="prefix">The member names from the item to the value.</param>
    /// <param name="changes">The changes found so far.</param>
    private static void Copy(ApiModel model, IEntityType type, object value, IReadOnlyList<string> prefix, List<PropertyChange> changes)
    {
        foreach (var property in type.GetProperties())
        {
            if (!property.IsKey()
                && !property.IsConcurrencyToken
                && property.ValueGenerated == ValueGenerated.Never
                && !property.IsShadowProperty()
                && property.PropertyInfo?.SetMethod is not null
                && !model.IsHiddenProperty(type.ClrType, property.Name))
            {
                changes.Add(new PropertyChange([.. prefix, property.Name], property.GetGetter().GetClrValue(value)));
            }
        }

        // An owned reference without a value on the item leaves the entity's value as it is.
        foreach (var navigation in type.GetNavigations())
        {
            if (navigation is { ForeignKey.IsOwnership: true, IsOnDependent: false, IsCollection: false }
                && navigation.GetGetter().GetClrValue(value) is { } owned)
            {
                Copy(model, navigation.TargetEntityType, owned, [.. prefix, navigation.Name], changes);
            }
        }
    }

    private static InvalidOperationException NotChecked()
        => new("The replace reads its key and values from the item when it is checked; check it first.");
}
