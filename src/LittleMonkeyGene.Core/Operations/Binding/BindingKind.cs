namespace LittleMonkeyGene;

/// <summary>
/// What an operation is bound to.
/// </summary>
internal enum BindingKind
{
    /// <summary>Nothing; the operation stands alone.</summary>
    Unbound,

    /// <summary>One entity.</summary>
    Entity,

    /// <summary>An entity set.</summary>
    Collection,
}
