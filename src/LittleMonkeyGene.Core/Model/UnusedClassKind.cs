namespace LittleMonkeyGene;

/// <summary>
/// The role in which a listed class is not used by a context, which decides the startup log message.
/// </summary>
internal enum UnusedClassKind
{
    /// <summary>
    /// A hook class: it matches no entity of the context or is limited to other contexts.
    /// </summary>
    Hook,

    /// <summary>
    /// A caller context class limited to other contexts.
    /// </summary>
    CallerContext,
}
