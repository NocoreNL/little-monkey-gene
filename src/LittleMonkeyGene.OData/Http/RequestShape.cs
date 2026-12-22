namespace LittleMonkeyGene;

/// <summary>
/// The shape of a parsed path, as dispatch tells the handlers apart.
/// </summary>
internal enum RequestShape
{
    /// <summary>
    /// The path is an entity set alone.
    /// </summary>
    EntitySet,

    /// <summary>
    /// The path is an entity set and a key.
    /// </summary>
    Entity,

    /// <summary>
    /// Any other path: navigations, <c>$count</c>, keys after a navigation and operations.
    /// </summary>
    Other,

    /// <summary>
    /// The path ends in <c>$metadata</c>.
    /// </summary>
    Metadata,
}
