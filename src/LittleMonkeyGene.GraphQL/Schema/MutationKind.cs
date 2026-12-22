namespace LittleMonkeyGene;

/// <summary>
/// A mutation the schema gives an entity type, in the order its fields and types are written.
/// </summary>
internal enum MutationKind
{
    /// <summary>
    /// The insert mutation, <c>create{Entity}</c>.
    /// </summary>
    Insert,

    /// <summary>
    /// The update mutation, <c>update{Entity}</c>.
    /// </summary>
    Update,

    /// <summary>
    /// The delete mutation, <c>delete{Entity}</c>.
    /// </summary>
    Delete,
}
