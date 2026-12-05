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

    /// <summary>
    /// Initializes a new instance of the <see cref="ReplaceOperation{T}"/> class.
    /// </summary>
    /// <param name="binding">The hooks of the entity type.</param>
    /// <param name="item">The item that holds the key and the new values.</param>
    internal ReplaceOperation(EntityBinding<T> binding, T item)
        : base(binding)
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
        var type = db.Model.FindEntityType(typeof(T))
            ?? throw new InvalidOperationException($"{typeof(T).Name} is not an entity type of {db.GetType().Name}.");
        var itemType = type.GetDerivedTypesInclusive().FirstOrDefault(derived => derived.ClrType == _item.GetType()) ?? type;
        if (RelatedEntities.Refuse(itemType, _item, Binding.SetName) is { } related)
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
        Copy(type, _item, [], _changes);
        return base.Check(db);
    }

    /// <summary>
    /// Adds a change for every property of a value that a replace copies, and for those of its owned references.
    /// </summary>
    /// <param name="type">The entity type of the value.</param>
    /// <param name="value">The item, or one of its owned values.</param>
    /// <param name="prefix">The member names from the item to the value.</param>
    /// <param name="changes">The changes found so far.</param>
    private static void Copy(IEntityType type, object value, IReadOnlyList<string> prefix, List<PropertyChange> changes)
    {
        foreach (var property in type.GetProperties())
        {
            if (!property.IsKey()
                && !property.IsConcurrencyToken
                && property.ValueGenerated == ValueGenerated.Never
                && !property.IsShadowProperty()
                && property.PropertyInfo?.SetMethod is not null)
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
                Copy(navigation.TargetEntityType, owned, [.. prefix, navigation.Name], changes);
            }
        }
    }

    private static InvalidOperationException NotChecked()
        => new("The replace reads its key and values from the item when it is checked; check it first.");
}
