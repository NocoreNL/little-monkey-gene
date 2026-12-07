namespace LittleMonkeyGene.Generators.Analyzers;

/// <summary>
/// The kind of class whose constructor the constructor checks look at, which words their advice.
/// </summary>
internal enum ConstructorOwner
{
    /// <summary>A hook class.</summary>
    Hook,

    /// <summary>A caller context class.</summary>
    CallerContext,

    /// <summary>An operation class.</summary>
    Operation,
}
