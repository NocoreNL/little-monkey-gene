namespace LittleMonkeyGene;

/// <summary>
/// The kind of operation the pipeline is performing on an entity.
/// </summary>
public enum Operation
{
    /// <summary>Entities are being read.</summary>
    Read,

    /// <summary>A new entity is being inserted.</summary>
    Insert,

    /// <summary>An existing entity is being updated.</summary>
    Update,

    /// <summary>An existing entity is being deleted.</summary>
    Delete,

    /// <summary>An operation (function or action) is being invoked; used only for authorizers of the operation itself.</summary>
    Invoke,
}
