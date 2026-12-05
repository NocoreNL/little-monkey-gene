namespace LittleMonkeyGene;

/// <summary>
/// Classifies why a hook stopped a request, independent of the wire protocol.
/// </summary>
public enum ProblemKind
{
    /// <summary>The caller is not allowed to perform the operation.</summary>
    Forbidden,

    /// <summary>The addressed entity set, navigation or entity does not exist for this caller.</summary>
    NotFound,

    /// <summary>The supplied data is not acceptable.</summary>
    Invalid,

    /// <summary>The operation conflicts with the current state of the data.</summary>
    Conflict,

    /// <summary>The entity was changed by someone else since the caller read it.</summary>
    PreconditionFailed,
}
