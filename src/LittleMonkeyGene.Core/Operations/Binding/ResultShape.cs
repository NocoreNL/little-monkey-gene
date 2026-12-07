namespace LittleMonkeyGene;

/// <summary>
/// How the result of an operation is delivered, decided from its declared type when the model is built.
/// </summary>
internal enum ResultShape
{
    /// <summary>A composable query over an exposed entity type.</summary>
    Query,

    /// <summary>One exposed entity.</summary>
    Entity,

    /// <summary>A list of exposed entities.</summary>
    EntityList,

    /// <summary>A value that is not an exposed entity.</summary>
    Value,

    /// <summary>Nothing.</summary>
    None,
}
