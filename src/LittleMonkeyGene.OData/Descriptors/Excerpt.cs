using System.Globalization;

namespace LittleMonkeyGene;

/// <summary>
/// Shortens a value a client sent before it is repeated in an error message, so that a large value does not
/// come back whole.
/// </summary>
internal static class Excerpt
{
    private const int MaxLength = 40;

    /// <summary>
    /// Formats a value, cut to its first characters and marked when it is longer.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The value as text, at most about forty characters.</returns>
    internal static string Of(object? value)
    {
        var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        return text.Length <= MaxLength ? text : string.Concat(text.AsSpan(0, MaxLength), "...");
    }
}
