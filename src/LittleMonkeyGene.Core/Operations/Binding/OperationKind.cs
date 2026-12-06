namespace LittleMonkeyGene;

/// <summary>
/// Whether an operation only reads or may write.
/// </summary>
internal enum OperationKind
{
    /// <summary>The operation reads and computes.</summary>
    Function,

    /// <summary>The operation may write, in one unit of work.</summary>
    Action,
}
