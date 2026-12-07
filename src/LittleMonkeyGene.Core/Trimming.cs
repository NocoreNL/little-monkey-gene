using System.Diagnostics.CodeAnalysis;

namespace LittleMonkeyGene;

/// <summary>
/// The member kinds Entity Framework Core needs preserved on entity types when trimming.
/// </summary>
internal static class Trimming
{
    /// <summary>
    /// The requirements Entity Framework Core declares on the type parameter of <c>DbContext.Set</c>.
    /// </summary>
    internal const DynamicallyAccessedMemberTypes EntityMembers =
        DynamicallyAccessedMemberTypes.PublicConstructors
        | DynamicallyAccessedMemberTypes.NonPublicConstructors
        | DynamicallyAccessedMemberTypes.PublicFields
        | DynamicallyAccessedMemberTypes.NonPublicFields
        | DynamicallyAccessedMemberTypes.PublicProperties
        | DynamicallyAccessedMemberTypes.NonPublicProperties
        | DynamicallyAccessedMemberTypes.Interfaces;

    /// <summary>
    /// The requirements Entity Framework Core declares on the context type parameter of <c>IDbContextFactory</c>.
    /// </summary>
    internal const DynamicallyAccessedMemberTypes ContextMembers =
        DynamicallyAccessedMemberTypes.PublicConstructors
        | DynamicallyAccessedMemberTypes.NonPublicConstructors
        | DynamicallyAccessedMemberTypes.PublicProperties;

    /// <summary>
    /// What the check of an operation's result type reads: its public properties and fields, and the interfaces it
    /// implements, so that an entity it could carry is seen in a trimmed or Native AOT application too.
    /// </summary>
    internal const DynamicallyAccessedMemberTypes ResultMembers =
        DynamicallyAccessedMemberTypes.PublicProperties
        | DynamicallyAccessedMemberTypes.PublicFields
        | DynamicallyAccessedMemberTypes.Interfaces;
}
