namespace LittleMonkeyGene;

/// <summary>
/// The context of an authorization decision for an entity type.
/// </summary>
public sealed class AuthorizeContext : HookContext
{
    /// <summary>
    /// Gets the operation the caller wants to perform.
    /// </summary>
    public required Operation Operation { get; init; }
}
