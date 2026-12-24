using System.ComponentModel;

namespace LittleMonkeyGene;

/// <summary>
/// The parsed form of a context's API configuration, filled by <see cref="ApiConfiguration{TContext}"/> and read by
/// <see cref="ApiModelBuilder"/>. Generated code passes it along; it is not meant to be used directly.
/// </summary>
/// <remarks>
/// For code the source generator writes; not a supported API, and it can change in any release. The generator
/// ships with the library, so the code it writes always matches this version.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class ApiConfigurationRecord
{
    internal ApiConfigurationRecord()
    {
    }

    /// <summary>
    /// Gets the entity sets that are left out of the API, with their entity types, in declaration order.
    /// </summary>
    internal List<ConfiguredSet> HiddenSets { get; } = [];

    /// <summary>
    /// Gets the entity sets that are reachable only through navigations, in declaration order.
    /// </summary>
    internal List<ConfiguredSet> NestedOnlySets { get; } = [];

    /// <summary>
    /// Gets the navigations and scalar properties that are left out of the API, in declaration order.
    /// </summary>
    internal List<ConfiguredMember> HiddenMembers { get; } = [];
}
