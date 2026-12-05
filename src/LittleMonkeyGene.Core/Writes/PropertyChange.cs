namespace LittleMonkeyGene;

/// <summary>
/// One property a caller sets in an update: the member path from the entity and the new value.
/// </summary>
/// <param name="Path">The member names from the entity, such as <c>["Price"]</c> or <c>["Address", "City"]</c>.</param>
/// <param name="Value">The new value.</param>
internal sealed record PropertyChange(IReadOnlyList<string> Path, object? Value);
