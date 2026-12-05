using System.Diagnostics.CodeAnalysis;

namespace LittleMonkeyGene;

/// <summary>
/// The update of one entity: the caller names the properties to set; the others keep the values the database holds.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
internal sealed class UpdateOperation<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T> : ChangeOperation<T>
    where T : class
{
    /// <summary>
    /// Initializes a new instance of the <see cref="UpdateOperation{T}"/> class.
    /// </summary>
    /// <param name="binding">The hooks of the entity type.</param>
    /// <param name="key">The key value; for a composite key an <see cref="object"/> array in key order.</param>
    /// <param name="changes">The properties to set, each with its new value.</param>
    /// <param name="expected">The concurrency token the caller read the entity with, if any.</param>
    internal UpdateOperation(EntityBinding<T> binding, object key, IReadOnlyList<PropertyChange> changes, ConcurrencyToken? expected)
        : base(binding, expected)
    {
        Key = key;
        Changes = changes;
    }

    /// <inheritdoc/>
    private protected override object Key { get; }

    /// <inheritdoc/>
    private protected override IReadOnlyList<PropertyChange> Changes { get; }

    /// <inheritdoc/>
    /// <remarks>An update sets members of the owned values the entity has; it does not create them.</remarks>
    private protected override bool CreatesOwnedValues => false;
}
