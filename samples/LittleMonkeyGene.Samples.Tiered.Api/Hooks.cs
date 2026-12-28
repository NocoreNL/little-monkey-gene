using LittleMonkeyGene.Samples.Tiered.Data;

namespace LittleMonkeyGene.Samples.Tiered.Api;

/// <summary>
/// Refuses an item with a negative quantity. The hook lives in the API project, beside the declaration, and the
/// generator registers it for <see cref="InventoryContext"/>.
/// </summary>
internal sealed class QuantityCheck : IValidate<Item>
{
    /// <inheritdoc/>
    public ValueTask<HookResult> Validate(Item item, WriteContext<Item> context)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Quantity < 0
            ? HookResult.Reject(ProblemKind.Invalid, "The quantity of an item cannot be negative.")
            : HookResult.Continue;
    }
}
