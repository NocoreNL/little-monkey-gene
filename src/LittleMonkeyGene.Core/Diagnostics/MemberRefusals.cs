namespace LittleMonkeyGene;

/// <summary>
/// The refusal of a member a caller names but cannot use, shared by the in-process guard, the projection and the
/// in-process update, so that a property the configuration hides reads exactly as one the model does not map.
/// </summary>
internal static class MemberRefusals
{
    /// <summary>
    /// Gives the reason a caller cannot use a member, without a final period, so that it can end a longer message. It
    /// does not say why: a hidden property and a member the model does not map get the same words.
    /// </summary>
    /// <param name="entityType">The entity type the member is read on.</param>
    /// <param name="member">The name of the member.</param>
    /// <returns>The reason, <c>{Type}.{Member} is not part of the API</c>.</returns>
    internal static string NotPartOfTheApi(Type entityType, string member) => $"{entityType.Name}.{member} is not part of the API";
}
