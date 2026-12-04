namespace LittleMonkeyGene;

/// <summary>
/// Limits and defaults of one OData endpoint, set with the <c>configure</c> callback of
/// <see cref="ODataEndpointRouteBuilderExtensions.MapOData{TContext}"/>.
/// </summary>
public sealed class ODataOptions
{
    /// <summary>
    /// Gets or sets the most entities one response holds; a larger result gets a next link. The default is 100.
    /// </summary>
    public int PageSize { get; set; } = 100;

    /// <summary>
    /// Gets or sets the longest request URL, path and query, in characters; a longer one is refused with <c>400</c>.
    /// The default is 4096.
    /// </summary>
    public int MaxUrlLength { get; set; } = 4096;

    /// <summary>
    /// Gets or sets the deepest <c>$filter</c> expression the parser accepts; a deeper one is refused with
    /// <c>400</c>. The default is 32.
    /// </summary>
    public int MaxFilterDepth { get; set; } = 32;

    /// <summary>
    /// Gets or sets the most nodes a <c>$filter</c> expression may have; a larger one is refused with <c>400</c>.
    /// The default is 200.
    /// </summary>
    public int MaxFilterNodeCount { get; set; } = 200;

    /// <summary>
    /// Checks that every limit is positive.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A limit is zero or negative.</exception>
    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(PageSize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxUrlLength);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxFilterDepth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxFilterNodeCount);
    }
}
