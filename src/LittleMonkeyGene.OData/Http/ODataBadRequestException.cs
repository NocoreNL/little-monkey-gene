namespace LittleMonkeyGene;

/// <summary>
/// Refuses a request with <c>400 Bad Request</c>. Throw it from the <c>values</c> callback of
/// <see cref="ODataEndpointRouteBuilderExtensions.MapOData{TContext}"/>, for example when a header that carries a
/// caller value is malformed; the message is returned to the client, so it must not contain server detail.
/// </summary>
/// <param name="message">The message, which is safe to return to the client.</param>
public sealed class ODataBadRequestException(string message) : Exception(message);
