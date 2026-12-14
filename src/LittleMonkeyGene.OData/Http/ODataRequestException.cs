using Microsoft.AspNetCore.Http;

namespace LittleMonkeyGene;

/// <summary>
/// A request the OData adapter refuses, with the status, error code and message that answer it. The message is safe
/// to return to the client. It covers a construct that cannot be translated (<c>400</c>), a path that addresses nothing
/// (<c>404</c>), a method the resource does not support (<c>405</c> with an <c>Allow</c> header), a body that is too
/// large (<c>413</c>) and a body that is not OData JSON (<c>415</c>). The public <see cref="ODataBadRequestException"/>, thrown by hooks, is separate.
/// </summary>
internal sealed class ODataRequestException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ODataRequestException"/> class.
    /// </summary>
    /// <param name="statusCode">The HTTP status code that answers the request.</param>
    /// <param name="code">The code of the OData error payload.</param>
    /// <param name="message">The message, which is safe to return to the client.</param>
    internal ODataRequestException(int statusCode, string code, string message)
        : base(message)
    {
        StatusCode = statusCode;
        Code = code;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ODataRequestException"/> class.
    /// </summary>
    /// <param name="statusCode">The HTTP status code that answers the request.</param>
    /// <param name="code">The code of the OData error payload.</param>
    /// <param name="message">The message, which is safe to return to the client.</param>
    /// <param name="innerException">The exception that caused this one.</param>
    internal ODataRequestException(int statusCode, string code, string message, Exception innerException)
        : base(message, innerException)
    {
        StatusCode = statusCode;
        Code = code;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ODataRequestException"/> class for a method the resource does not
    /// support: <c>405</c>, code <c>MethodNotAllowed</c>.
    /// </summary>
    /// <param name="allow">The methods the resource supports, as the <c>Allow</c> header lists them.</param>
    /// <param name="message">The message, which is safe to return to the client.</param>
    internal ODataRequestException(string allow, string message)
        : this(StatusCodes.Status405MethodNotAllowed, "MethodNotAllowed", message)
    {
        Allow = allow;
    }

    /// <summary>
    /// Gets the HTTP status code that answers the request.
    /// </summary>
    internal int StatusCode { get; }

    /// <summary>
    /// Gets the code of the OData error payload.
    /// </summary>
    internal string Code { get; }

    /// <summary>
    /// Gets the methods the resource supports, as the <c>Allow</c> header lists them; <see langword="null"/> unless the
    /// status is <c>405</c>.
    /// </summary>
    internal string? Allow { get; }

    /// <summary>
    /// Makes the exception for a request that cannot be translated or is malformed: <c>400</c>.
    /// </summary>
    /// <param name="message">The message, naming the construct; safe to return to the client.</param>
    /// <returns>The exception.</returns>
    internal static ODataRequestException BadRequest(string message)
        => new(StatusCodes.Status400BadRequest, "BadRequest", message);

    /// <summary>
    /// Makes the exception that refuses an insert into a set whose entities cannot be created: <c>400</c>.
    /// </summary>
    /// <param name="set">The set, which has no factory of new entities.</param>
    /// <returns>The exception.</returns>
    internal static ODataRequestException CannotCreate(EntitySet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        return BadRequest($"Entity set '{set.Name}' cannot be created over OData: {set.ClrType.Name} has no constructor without parameters that the generated code can call.");
    }

    /// <summary>
    /// Makes the exception for a request that cannot be translated or is malformed: <c>400</c>.
    /// </summary>
    /// <param name="message">The message, naming the construct; safe to return to the client.</param>
    /// <param name="innerException">The exception that caused this one.</param>
    /// <returns>The exception.</returns>
    internal static ODataRequestException BadRequest(string message, Exception innerException)
        => new(StatusCodes.Status400BadRequest, "BadRequest", message, innerException);

    /// <summary>
    /// Makes the exception for a path that addresses nothing: <c>404</c>.
    /// </summary>
    /// <param name="message">The message, which is safe to return to the client.</param>
    /// <returns>The exception.</returns>
    internal static ODataRequestException NotFound(string message)
        => new(StatusCodes.Status404NotFound, "NotFound", message);

    /// <summary>
    /// Makes the exception for a body that is not OData JSON: <c>415</c>.
    /// </summary>
    /// <param name="message">The message, which is safe to return to the client.</param>
    /// <returns>The exception.</returns>
    internal static ODataRequestException UnsupportedMediaType(string message)
        => new(StatusCodes.Status415UnsupportedMediaType, "UnsupportedMediaType", message);

    /// <summary>
    /// Makes the exception for a body that is not OData JSON: <c>415</c>.
    /// </summary>
    /// <param name="message">The message, which is safe to return to the client.</param>
    /// <param name="innerException">The exception that caused this one.</param>
    /// <returns>The exception.</returns>
    internal static ODataRequestException UnsupportedMediaType(string message, Exception innerException)
        => new(StatusCodes.Status415UnsupportedMediaType, "UnsupportedMediaType", message, innerException);

    /// <summary>
    /// Makes the exception for a body larger than <see cref="ODataOptions.MaxBodySize"/>: <c>413</c>.
    /// </summary>
    /// <param name="limit">The largest body accepted, in bytes.</param>
    /// <returns>The exception.</returns>
    internal static ODataRequestException PayloadTooLarge(long limit)
        => new(StatusCodes.Status413PayloadTooLarge, "PayloadTooLarge", $"The request body is larger than {limit} bytes.");

    /// <summary>
    /// Makes the exception for a method the resource does not support: <c>405</c> with an <c>Allow</c> header.
    /// </summary>
    /// <param name="allow">The methods the resource supports, as the <c>Allow</c> header lists them.</param>
    /// <param name="message">The message, which is safe to return to the client.</param>
    /// <returns>The exception.</returns>
    internal static ODataRequestException MethodNotAllowed(string allow, string message)
        => new(allow, message);
}
