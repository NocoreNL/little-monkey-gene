namespace LittleMonkeyGene;

/// <summary>
/// The values of an entity's concurrency tokens as a query reads them: one value and the values after it. A reader of
/// this shape is built from constructor calls, which need no dynamic code; an array initializer would (IL3050 under
/// Native AOT).
/// </summary>
/// <param name="Value">The value of this token.</param>
/// <param name="Next">The values of the tokens after it; <see langword="null"/> after the last.</param>
internal sealed record TokenValues(object? Value, TokenValues? Next)
{
    /// <summary>
    /// Gives the values in token order.
    /// </summary>
    /// <returns>One value per token.</returns>
    internal IReadOnlyList<object?> ToList()
    {
        var values = new List<object?>();
        for (var current = this; current is not null; current = current.Next)
        {
            values.Add(current.Value);
        }

        return values;
    }
}
