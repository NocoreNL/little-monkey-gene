using System.Globalization;

namespace LittleMonkeyGene;

/// <summary>
/// Formats a key for a message, and gives the problem of a key that no visible entity has, so that a write through
/// the core and a read through an adapter answer a missing key with the same message.
/// </summary>
internal static class KeyText
{
    /// <summary>
    /// Gives the problem of a key that no visible entity has. A missing entity and one the filters hide give the same
    /// problem, so that a caller cannot tell them apart.
    /// </summary>
    /// <param name="setName">The name of the set.</param>
    /// <param name="key">The key value; for a composite key an <see cref="object"/> array in key order.</param>
    /// <returns>A <see cref="ProblemKind.NotFound"/> problem.</returns>
    internal static Problem NotFound(string setName, object key)
        => new(ProblemKind.NotFound, $"There is no {setName} with key {Format(key)}.");

    /// <summary>
    /// Formats a key for a message: a single value as it is, the parts of a composite key as (v1, v2). Invariant, so
    /// that a message does not depend on the server's culture.
    /// </summary>
    /// <param name="key">The key value; for a composite key an <see cref="object"/> array in key order.</param>
    /// <returns>The formatted key.</returns>
    internal static string Format(object key)
        => key is object?[] parts
            ? parts.Length == 1
                ? FormatValue(parts[0])
                : $"({string.Join(", ", parts.Select(FormatValue))})"
            : FormatValue(key);

    private static string FormatValue(object? value) => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
}
