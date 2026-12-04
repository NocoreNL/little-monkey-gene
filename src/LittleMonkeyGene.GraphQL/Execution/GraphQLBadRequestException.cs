namespace LittleMonkeyGene;

/// <summary>
/// Refuses a GraphQL request, or one field of it, as a bad request: an argument the adapter cannot accept, such as a
/// value that does not fit the property it is compared with, or a caller value the host's callback rejects. Throw it
/// from the <c>values</c> callback of <c>MapGraphQLApi</c>, for example when a header that carries a caller value is
/// malformed. The message is returned to the client, so it must not contain server detail; the adapter answers it as
/// an error with the code <c>INVALID_ARGUMENT</c>.
/// </summary>
/// <param name="message">The message, naming what is refused and why, which is safe to return to the client.</param>
public sealed class GraphQLBadRequestException(string message) : Exception(message);
