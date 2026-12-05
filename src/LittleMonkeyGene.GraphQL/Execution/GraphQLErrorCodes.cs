namespace LittleMonkeyGene;

/// <summary>
/// The <c>extensions.code</c> values of the errors the adapter's resolvers produce.
/// </summary>
internal static class GraphQLErrorCodes
{
    /// <summary>
    /// A hook refused an anonymous caller.
    /// </summary>
    internal const string NotAuthenticated = "AUTH_NOT_AUTHENTICATED";

    /// <summary>
    /// A hook refused an authenticated caller.
    /// </summary>
    internal const string NotAuthorized = "AUTH_NOT_AUTHORIZED";

    /// <summary>
    /// The entity set or the entity does not exist.
    /// </summary>
    internal const string NotFound = "NOT_FOUND";

    /// <summary>
    /// A hook refused the item as invalid.
    /// </summary>
    internal const string Invalid = "INVALID";

    /// <summary>
    /// The item conflicts with an existing one.
    /// </summary>
    internal const string Conflict = "CONFLICT";

    /// <summary>
    /// The entity was changed by someone else since the caller read it.
    /// </summary>
    internal const string PreconditionFailed = "PRECONDITION_FAILED";

    /// <summary>
    /// An argument, a caller value or a selection the adapter refuses; the message names it.
    /// </summary>
    internal const string InvalidArgument = "INVALID_ARGUMENT";

    /// <summary>
    /// A server fault; it is logged and answered without detail.
    /// </summary>
    internal const string Internal = "INTERNAL";
}
