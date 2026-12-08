using System.ComponentModel;

namespace LittleMonkeyGene;

/// <summary>
/// Lists the hook classes and caller context classes of a project without a context marked <c>[ApiContext]</c>, so
/// that the generator of the context's project can register them. The generator writes this attribute; it is not meant
/// to be applied by hand.
/// </summary>
/// <param name="types">The public hook and caller context classes of the assembly, ordered by full name.</param>
[EditorBrowsable(EditorBrowsableState.Never)]
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
public sealed class LittleMonkeyGeneHooksAttribute(params Type[] types) : Attribute
{
    /// <summary>
    /// Gets the listed hook and caller context classes.
    /// </summary>
    public IReadOnlyList<Type> Types { get; } = types;
}
