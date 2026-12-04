namespace LittleMonkeyGene;

/// <summary>
/// An argument of a GraphQL request that the adapter refuses, such as a value that does not fit the property it is
/// compared with, or a caller value the host's callback rejects. The message is safe to return to the client; the
/// adapter answers it as an error with the code <c>INVALID_ARGUMENT</c>.
/// </summary>
/// <param name="message">The message, naming the argument and why it is refused.</param>
public sealed class GraphQLArgumentException(string message) : Exception(message);
